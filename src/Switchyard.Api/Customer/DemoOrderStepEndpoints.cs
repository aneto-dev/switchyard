using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Api.Access;
using Switchyard.Api.Operations;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using Switchyard.Ordering.Application.Customers;
using Switchyard.Ordering.Domain.Orders;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Infrastructure.Persistence;
using ActionResult = Microsoft.AspNetCore.Http.HttpResults.Results<
    Microsoft.AspNetCore.Http.HttpResults.Ok<Switchyard.Api.Operations.OperationsActionResponse>,
    Microsoft.AspNetCore.Http.HttpResults.NotFound,
    Microsoft.AspNetCore.Http.HttpResults.Conflict<Switchyard.Api.Operations.OperationsActionRejectedResponse>,
    Microsoft.AspNetCore.Http.HttpResults.ValidationProblem>;

namespace Switchyard.Api.Customer;

// Step is the one the page offered. It must still be the next step, so a stale page cannot skip ahead.
public sealed record DemoOrderStepRequest(Guid RequestId, string? Step);

public sealed record DemoOrderStepResponse(string Step);

public sealed record DemoOrderStepRejectedResponse(string Reason);

public static class DemoOrderStepEndpoints
{
    public static IEndpointRouteBuilder MapDemoOrderStepEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapPost("/api/customer/orders/{orderId:guid}/demo-steps", TakeAsync)
                 .WithName("TakeDemoOrderStep")
                 .WithTags("Customer")
                 .RequireAuthorization()
                 .RequireRateLimiting(RateLimiting.DemoOrderStepPolicy);

        return endpoints;
    }

    private static async Task<Results<Ok<DemoOrderStepResponse>, NotFound, Conflict<DemoOrderStepRejectedResponse>, ValidationProblem>> TakeAsync(
        Guid orderId, DemoOrderStepRequest request, ClaimsPrincipal user, ICustomerOrderQueries orders,
        IOperationsFulfilmentQueries fulfilment, IOperationsReturnsQueries returns, FulfilmentDbContext fulfilmentDb,
        ReturnsDbContext returnsDb, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (request.RequestId == Guid.Empty)
        {
            errors["requestId"] = ["A request ID is required."];
        }

        if (!Enum.GetNames<DemoOrderStep>().Contains(request.Step, StringComparer.Ordinal))
        {
            errors["step"] = [$"Step must be one of: {string.Join(", ", Enum.GetNames<DemoOrderStep>())}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Ownership first, so another session's order is indistinguishable from a missing one.
        var order = await orders.GetAsync(CustomerOrderEndpoints.OwnerOf(user), orderId, cancellationToken);

        if (order is null)
        {
            return TypedResults.NotFound();
        }

        var next = order.Status == OrderStatus.Confirmed
            ? DemoOrderSteps.Next(
                await fulfilment.GetByOrderIdAsync(orderId, cancellationToken),
                await returns.GetByOrderIdAsync(orderId, cancellationToken))
            : null;

        if (next is null || next.Step.ToString() != request.Step)
        {
            return Rejected();
        }

        var action = new OperationsActionRequest(request.RequestId);

        var accepted = next.Step switch
        {
            // Operators prepare and pack separately. If only the first half succeeds, Pack is still next.
            DemoOrderStep.Pack =>
                await PrepareIfNeededAsync() &&
                Accepted(await FulfilmentActionEndpoints.PackAsync(
                    orderId, action, fulfilment, fulfilmentDb, timeProvider, cancellationToken)),
            DemoOrderStep.Dispatch => Accepted(await FulfilmentActionEndpoints.DispatchAsync(
                orderId, next.TargetId!.Value, action, fulfilment, fulfilmentDb, timeProvider, cancellationToken)),
            DemoOrderStep.Deliver => Accepted(await FulfilmentActionEndpoints.DeliverAsync(
                orderId, next.TargetId!.Value, action, fulfilment, fulfilmentDb, timeProvider, cancellationToken)),
            DemoOrderStep.ReceiveReturn => Accepted(await ReturnActionEndpoints.ReceiveAsync(
                orderId, next.TargetId!.Value, action, returns, returnsDb, timeProvider, cancellationToken)),
            _ => throw new InvalidOperationException($"Unsupported demo step '{next.Step}'.")
        };

        return accepted ? TypedResults.Ok(new DemoOrderStepResponse(next.Step.ToString())) : Rejected();

        async Task<bool> PrepareIfNeededAsync()
        {
            var view = await fulfilment.GetByOrderIdAsync(orderId, cancellationToken);

            return view is not null &&
                   (OperationsFulfilmentActions.RemainingToPrepare(view).Count == 0 ||
                    Accepted(await FulfilmentActionEndpoints.PrepareAsync(
                        orderId, action, fulfilment, fulfilmentDb, timeProvider, cancellationToken)));
        }
    }

    private static bool Accepted(ActionResult result) => result.Result is Ok<OperationsActionResponse>;

    // The operator's reasons can name internal state, so the customer gets a general one.
    private static Conflict<DemoOrderStepRejectedResponse> Rejected() =>
        TypedResults.Conflict(new DemoOrderStepRejectedResponse("The order has moved on or isn't ready for that step yet."));
}
