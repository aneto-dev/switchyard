using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Api.Access;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Application.Receipts;
using Switchyard.Returns.Application.Requests;
using Switchyard.Returns.Domain.Eligibility;
using Switchyard.Returns.Infrastructure.Persistence;
using ActionResult = Microsoft.AspNetCore.Http.HttpResults.Results<
    Microsoft.AspNetCore.Http.HttpResults.Ok<Switchyard.Api.Operations.OperationsActionResponse>,
    Microsoft.AspNetCore.Http.HttpResults.NotFound,
    Microsoft.AspNetCore.Http.HttpResults.Conflict<Switchyard.Api.Operations.OperationsActionRejectedResponse>,
    Microsoft.AspNetCore.Http.HttpResults.ValidationProblem>;

namespace Switchyard.Api.Operations;

// The action ID becomes the return request or receipt ID, so a repeated click replays.
public sealed record AuthoriseReturnActionRequest(Guid ActionId, Guid OrderLineId, int Quantity);

// Explicit operator intents over Returns (ADR-0004).
public static class ReturnActionEndpoints
{
    public static IEndpointRouteBuilder MapReturnActionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("/api/operations/orders/{orderId:guid}/returns")
                             .WithTags("Operations")
                             .RequireAuthorization(OperationsAccess.ActPolicy);

        group.MapPost("/requests", AuthoriseAsync).WithName("AuthoriseOperationsReturn");
        group.MapPost("/requests/{returnRequestId:guid}/receipts", ReceiveAsync).WithName("ReceiveOperationsReturn");

        return endpoints;
    }

    private static Task<ActionResult> AuthoriseAsync(
        Guid orderId, AuthoriseReturnActionRequest request, IOperationsReturnsQueries queries, ReturnsDbContext dbContext,
        TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (request.OrderLineId == Guid.Empty)
        {
            errors["orderLineId"] = ["An order line is required."];
        }

        if (request.Quantity < 1)
        {
            errors["quantity"] = ["Quantity must be at least 1."];
        }

        return RunAsync(orderId, request.ActionId, errors, queries, async view =>
        {
            if (view.Requests.Any(candidate => candidate.ReturnRequestId == request.ActionId))
            {
                return Replayed();
            }

            var line = view.Lines.SingleOrDefault(candidate => candidate.OrderLineId == request.OrderLineId);

            if (line is null)
            {
                return TypedResults.NotFound();
            }

            var returnable = OperationsReturnActions.ReturnableQuantity(line);

            if (request.Quantity > returnable)
            {
                return Rejected(returnable == 0
                    ? "Every delivered item is already returned or awaiting return."
                    : $"Only {returnable} can be returned on this line.");
            }

            var result = await new AuthoriseReturnRequestHandler(
                    new EfReturnEligibilityRepository(dbContext), new EfReturnsUnitOfWork(dbContext))
                .HandleAsync(
                    new AuthoriseReturnRequestCommand(
                        request.ActionId,
                        orderId,
                        [new AuthoriseReturnRequestLine(request.OrderLineId, request.Quantity)],
                        timeProvider.GetUtcNow()),
                    cancellationToken);

            return TypedResults.Ok(new OperationsActionResponse(result.Replayed));
        }, cancellationToken);
    }

    internal static Task<ActionResult> ReceiveAsync(
        Guid orderId, Guid returnRequestId, OperationsActionRequest request, IOperationsReturnsQueries queries,
        ReturnsDbContext dbContext, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        RunAsync(orderId, request.ActionId, [], queries, async view =>
        {
            var returnRequest = view.Requests.SingleOrDefault(candidate => candidate.ReturnRequestId == returnRequestId);

            if (returnRequest is null)
            {
                return TypedResults.NotFound();
            }

            if (returnRequest.Receipts.Any(receipt => receipt.ReturnReceiptId == request.ActionId))
            {
                return Replayed();
            }

            var outstanding = OperationsReturnActions.Outstanding(returnRequest);

            if (outstanding.Count == 0)
            {
                return Rejected("Already received in full.");
            }

            // Receiving values the items from Returns' commercial snapshot and requests the refund in
            // the same Returns transaction.
            var result = await new ReceiveReturnHandler(
                    new EfReturnEligibilityRepository(dbContext),
                    new EfReturnCommercialSnapshotRepository(dbContext),
                    new EfReturnsOutboxStore(dbContext),
                    new EfReturnRefundRepository(dbContext),
                    new EfReturnsUnitOfWork(dbContext))
                .HandleAsync(
                    new ReceiveReturnCommand(
                        request.ActionId,
                        returnRequestId,
                        orderId,
                        outstanding.Select(line => new ReceiveReturnLine(line.OrderLineId, line.Quantity)).ToArray(),
                        timeProvider.GetUtcNow()),
                    cancellationToken);

            return TypedResults.Ok(new OperationsActionResponse(result.Replayed));
        }, cancellationToken);

    private static async Task<ActionResult> RunAsync(
        Guid orderId,
        Guid actionId,
        Dictionary<string, string[]> errors,
        IOperationsReturnsQueries queries,
        Func<OperationsReturnsView, Task<ActionResult>> action,
        CancellationToken cancellationToken)
    {
        if (actionId == Guid.Empty)
        {
            errors["actionId"] = ["An action ID is required."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var view = await queries.GetByOrderIdAsync(orderId, cancellationToken);

        if (view is null)
        {
            return TypedResults.NotFound();
        }

        try
        {
            return await action(view);
        }
        // Another operator got there first, or the order is not ready; the domain enforces the same rules.
        catch (Exception exception) when (exception is InvalidOperationException
                                              or ReturnRequestConflictException
                                              or ReturnQuantityNotEligibleException
                                              or ReturnReceiptConflictException
                                              or ReturnReceiptQuantityNotAuthorisedException
                                              or ReturnCommercialSnapshotMissingException
                                              or ReturnCommercialSnapshotMissingLineException)
        {
            return Rejected(exception.Message);
        }
    }

    private static Ok<OperationsActionResponse> Replayed() => TypedResults.Ok(new OperationsActionResponse(Replayed: true));

    private static Conflict<OperationsActionRejectedResponse> Rejected(string reason) =>
        TypedResults.Conflict(new OperationsActionRejectedResponse(reason));
}
