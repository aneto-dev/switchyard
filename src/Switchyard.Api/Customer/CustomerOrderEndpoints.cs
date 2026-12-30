using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Switchyard.Api.Access;
using Switchyard.Fulfilment.Application.Cancellations;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Application.Units;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using Switchyard.Ordering.Application.Customers;
using Switchyard.Ordering.Application.Operations;
using Switchyard.Ordering.Domain.Orders;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Application.Requests;
using Switchyard.Returns.Domain.Eligibility;
using Switchyard.Returns.Infrastructure.Persistence;

namespace Switchyard.Api.Customer;

// The list explains no failures: the reason needs the order's detail, so it is shown there.
public sealed record CustomerOrderSummaryResponse(
    Guid OrderId, string OrderNumber, string State, decimal TotalAmount, string Currency, DateTimeOffset CreatedAtUtc);

// CanCancel is true while the order is confirmed and nothing has been prepared yet.
public sealed record CustomerOrderResponse(
    Guid OrderId, string OrderNumber, string State, string? Problem, decimal TotalAmount, string Currency,
    DateTimeOffset CreatedAtUtc, IReadOnlyList<CustomerOrderLineResponse> Lines,
    IReadOnlyList<CustomerShipmentResponse> Shipments, IReadOnlyList<CustomerReturnResponse> Returns, bool CanCancel);

// ReturnableQuantity is what the customer can still ask to return: delivered, and not already
// returned or on its way back.
public sealed record CustomerOrderLineResponse(
    Guid OrderLineId, string SkuCode, string ProductName, int Quantity, decimal UnitPriceAmount, decimal LineTotalAmount,
    string Currency, int ReturnableQuantity);

public sealed record CustomerReturnResponse(
    Guid ReturnRequestId, string State, int ItemQuantity, decimal RefundAmount, string Currency, DateTimeOffset RequestedAtUtc);

// The customer supplies a fresh request ID per form, so a repeated submit replays instead of
// asking twice.
public sealed record CustomerReturnRequest(Guid RequestId, IReadOnlyList<CustomerReturnLineRequest?>? Lines);

public sealed record CustomerReturnLineRequest(Guid OrderLineId, int Quantity);

public sealed record CustomerReturnRequestedResponse(Guid ReturnRequestId, bool Replayed);

public sealed record CustomerReturnRejectedResponse(string Reason);

// Like a return, the customer supplies a fresh request ID per form; it becomes the cancellation ID.
public sealed record CustomerCancellationRequest(Guid RequestId);

public sealed record CustomerCancellationResponse(bool Replayed);

public sealed record CustomerCancellationRejectedResponse(string Reason);

// NextDemoStep is the step the visitor may take in the warehouse's place, when the demo allows it.
public sealed record CustomerOrderTimelineResponse(
    IReadOnlyList<CustomerTimelineEntryResponse> Steps, string? NextDemoStep);

public sealed record CustomerTimelineEntryResponse(string Step, string Status, DateTimeOffset? OccurredAtUtc);

public sealed record CustomerShipmentResponse(int ItemQuantity, DateTimeOffset? DispatchedAtUtc, DateTimeOffset? DeliveredAtUtc);

public static class CustomerOrderEndpoints
{
    private const int MaxListedOrders = 50;
    private const int MaxReturnLines = 50;

    public static IEndpointRouteBuilder MapCustomerOrderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("/api/customer/orders")
                             .WithTags("Customer")
                             .RequireAuthorization();

        group.MapGet(string.Empty, ListAsync).WithName("ListCustomerOrders");
        group.MapGet("/{orderId:guid}", GetAsync).WithName("GetCustomerOrder");
        group.MapGet("/{orderId:guid}/timeline", GetTimelineAsync).WithName("GetCustomerOrderTimeline");
        group.MapPost("/{orderId:guid}/returns", RequestReturnAsync)
             .WithName("RequestCustomerReturn")
             .RequireRateLimiting(RateLimiting.ReturnRequestPolicy);
        group.MapPost("/{orderId:guid}/cancellation", CancelAsync)
             .WithName("CancelCustomerOrder")
             .RequireRateLimiting(RateLimiting.CancellationPolicy);

        return endpoints;
    }

    private static async Task<Ok<CustomerOrderSummaryResponse[]>> ListAsync(
        ClaimsPrincipal user, ICustomerOrderQueries orders, CancellationToken cancellationToken)
    {
        var summaries = await orders.ListAsync(OwnerOf(user), MaxListedOrders, cancellationToken);

        // The list skips Fulfilment, so a confirmed order shows as Confirmed until it is opened.
        return TypedResults.Ok(summaries.Select(order => new CustomerOrderSummaryResponse(
                                            order.OrderId,
                                            order.OrderNumber,
                                            CustomerOrderStatus.Describe(
                                                order.Status, order.PlacementState, anyLineRejected: false,
                                                paymentFailureReason: null, shipments: []).State.ToString(),
                                            order.TotalAmount,
                                            order.Currency,
                                            order.CreatedAtUtc))
                                        .ToArray());
    }

    private static async Task<Results<Ok<CustomerOrderResponse>, NotFound>> GetAsync(
        Guid orderId, ClaimsPrincipal user, ICustomerOrderQueries orders, IOperationsFulfilmentQueries fulfilment,
        IOperationsReturnsQueries returnsQueries, CancellationToken cancellationToken)
    {
        // Not owned and not found look the same, so order IDs reveal nothing (ADR-0004).
        var order = await orders.GetAsync(OwnerOf(user), orderId, cancellationToken);

        if (order is null)
        {
            return TypedResults.NotFound();
        }

        var fulfilmentView = order.Status == OrderStatus.Confirmed
            ? await fulfilment.GetByOrderIdAsync(orderId, cancellationToken)
            : null;

        // Fulfilment decides a cancellation and Ordering catches up through the Worker, so the
        // customer sees it as soon as Fulfilment has accepted it.
        var status = fulfilmentView?.Status == FulfilmentRequestStatus.Cancelled ? OrderStatus.Cancelled : order.Status;
        var shipments = fulfilmentView?.Shipments ?? [];

        // Returns only knows the order once something has been delivered.
        var returns = status == OrderStatus.Confirmed
            ? await returnsQueries.GetByOrderIdAsync(orderId, cancellationToken)
            : null;

        var returnable = returns?.Lines.ToDictionary(
                             line => line.OrderLineId, OperationsReturnActions.ReturnableQuantity)
                         ?? [];

        var (state, problem) = CustomerOrderStatus.Describe(
            status,
            order.PlacementState,
            order.AnyLineRejected,
            order.PaymentFailureReason,
            shipments.Select(shipment => new ShipmentProgress(
                         shipment.DispatchedAtUtc is not null, shipment.DeliveredAtUtc is not null))
                     .ToArray());

        return TypedResults.Ok(new CustomerOrderResponse(
            order.OrderId,
            order.OrderNumber,
            state.ToString(),
            problem?.ToString(),
            order.TotalAmount,
            order.Currency,
            order.CreatedAtUtc,
            order.Lines.Select(line => new CustomerOrderLineResponse(
                            line.OrderLineId, line.SkuCode, line.ProductName, line.Quantity, line.UnitPriceAmount,
                            line.LineTotalAmount, line.Currency, returnable.GetValueOrDefault(line.OrderLineId)))
                       .ToArray(),
            shipments.Select(shipment => new CustomerShipmentResponse(
                         shipment.ItemQuantity, shipment.DispatchedAtUtc, shipment.DeliveredAtUtc))
                     .ToArray(),
            (returns?.Requests ?? []).Select(request => new CustomerReturnResponse(
                                          request.ReturnRequestId,
                                          CustomerReturnStatus.Describe(request).ToString(),
                                          request.Quantity,
                                          CustomerReturnStatus.RefundAmount(request),
                                          order.Currency,
                                          request.RequestedAtUtc))
                                      .ToArray(),
            fulfilmentView is not null && IsCancellable(fulfilmentView)));
    }

    // Reads the same per-context views as Operations, after the ownership check, and returns only the
    // curated steps.
    private static async Task<Results<Ok<CustomerOrderTimelineResponse>, NotFound>> GetTimelineAsync(
        Guid orderId, ClaimsPrincipal user, ICustomerOrderQueries orders, IOperationsOrderQueries placement,
        IOperationsFulfilmentQueries fulfilment, IOperationsReturnsQueries returns,
        IOptions<DemoOrderStepOptions> demoSteps, CancellationToken cancellationToken)
    {
        if (await orders.GetAsync(OwnerOf(user), orderId, cancellationToken) is null ||
            await placement.GetAsync(orderId, cancellationToken) is not { } order)
        {
            return TypedResults.NotFound();
        }

        var fulfilmentView = await fulfilment.GetByOrderIdAsync(orderId, cancellationToken);
        var returnsView = await returns.GetByOrderIdAsync(orderId, cancellationToken);
        var steps = CustomerOrderTimeline.Build(order, fulfilmentView, returnsView);
        var next = demoSteps.Value.Enabled && order.Status == OrderStatus.Confirmed
            ? DemoOrderSteps.Next(fulfilmentView, returnsView)
            : null;

        return TypedResults.Ok(new CustomerOrderTimelineResponse(
            steps.Select(entry => new CustomerTimelineEntryResponse(
                             entry.Step.ToString(), entry.Status.ToString(), entry.OccurredAtUtc))
                 .ToArray(),
            next?.Step.ToString()));
    }

    // The whole order is cancelled while nothing has been prepared. Fulfilment takes the decision
    // under its lock (ADR-0003), so an operator preparing at the same moment wins or loses cleanly.
    private static async Task<Results<Ok<CustomerCancellationResponse>, NotFound, Conflict<CustomerCancellationRejectedResponse>, ValidationProblem>> CancelAsync(
        Guid orderId, CustomerCancellationRequest request, ClaimsPrincipal user, ICustomerOrderQueries orders,
        IOperationsFulfilmentQueries fulfilment, FulfilmentDbContext dbContext, TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (request.RequestId == Guid.Empty)
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["requestId"] = ["A request ID is required."] });
        }

        // Ownership first, so another session's order is indistinguishable from a missing one.
        var order = await orders.GetAsync(OwnerOf(user), orderId, cancellationToken);

        if (order is null)
        {
            return TypedResults.NotFound();
        }

        if (order.Status == OrderStatus.Failed)
        {
            return CancellationRejected("This order wasn't completed, so there's nothing to cancel.");
        }

        // Pending, or confirmed but not yet handed to Fulfilment.
        var view = order.Status == OrderStatus.Pending
            ? null
            : await fulfilment.GetByOrderIdAsync(orderId, cancellationToken);

        if (view is null)
        {
            return CancellationRejected("We're still placing this order. Please try again in a moment.");
        }

        if (PreviousOutcome(view, request.RequestId) is { } previous)
        {
            return previous;
        }

        if (view.Status == FulfilmentRequestStatus.Cancelled)
        {
            return CancellationRejected("This order has already been cancelled.");
        }

        if (!IsCancellable(view))
        {
            return PreparationStarted();
        }

        try
        {
            var result = await new CancelOrderFulfilmentHandler(
                    new EfFulfilmentRequestRepository(dbContext), new EfFulfilmentOutboxStore(dbContext))
                .HandleAsync(
                    new CancelOrderFulfilmentCommand(orderId, request.RequestId, timeProvider.GetUtcNow()),
                    cancellationToken);

            return result.Outcome == FulfilmentCancellationOutcome.Accepted
                ? TypedResults.Ok(new CustomerCancellationResponse(result.Replayed))
                : PreparationStarted();
        }
        // The same request ID raced itself; the first one decided.
        catch (FulfilmentCancellationConflictException)
        {
            var current = await fulfilment.GetByOrderIdAsync(orderId, cancellationToken);

            return (current is null ? null : PreviousOutcome(current, request.RequestId)) ?? PreparationStarted();
        }
        catch (FulfilmentRequestNotFoundException)
        {
            return CancellationRejected("We're still placing this order. Please try again in a moment.");
        }
    }

    private static bool IsCancellable(OperationsFulfilmentView view) =>
        view.Status != FulfilmentRequestStatus.Cancelled &&
        view.Lines.All(line => line.PreparedQuantity == 0 && line.CancelledQuantity == 0);

    private static Results<Ok<CustomerCancellationResponse>, NotFound, Conflict<CustomerCancellationRejectedResponse>, ValidationProblem>? PreviousOutcome(
        OperationsFulfilmentView view, Guid requestId) =>
        view.Cancellations.SingleOrDefault(cancellation => cancellation.CancellationId == requestId) switch
        {
            null => null,
            { Outcome: FulfilmentCancellationOutcome.Accepted } => TypedResults.Ok(new CustomerCancellationResponse(Replayed: true)),
            _ => PreparationStarted()
        };

    private static Conflict<CustomerCancellationRejectedResponse> PreparationStarted() =>
        CancellationRejected("We've started preparing this order, so it can no longer be cancelled.");

    private static Conflict<CustomerCancellationRejectedResponse> CancellationRejected(string reason) =>
        TypedResults.Conflict(new CustomerCancellationRejectedResponse(reason));

    // Returns within what was delivered are authorised straight away; the customer then sends the
    // items back and an operator records their arrival, which starts the refund.
    private static async Task<Results<Ok<CustomerReturnRequestedResponse>, NotFound, Conflict<CustomerReturnRejectedResponse>, ValidationProblem>> RequestReturnAsync(
        Guid orderId, CustomerReturnRequest request, ClaimsPrincipal user, ICustomerOrderQueries orders,
        IOperationsReturnsQueries returnsQueries, ReturnsDbContext dbContext, TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request);

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var lines = request.Lines!.Select(line => line!).ToArray();

        // Ownership first, so another session's order is indistinguishable from a missing one.
        if (await orders.GetAsync(OwnerOf(user), orderId, cancellationToken) is null)
        {
            return TypedResults.NotFound();
        }

        var returns = await returnsQueries.GetByOrderIdAsync(orderId, cancellationToken);

        if (returns is null)
        {
            return Rejected("Nothing on this order has been delivered yet.");
        }

        if (returns.Requests.Any(existing => existing.ReturnRequestId == request.RequestId))
        {
            return TypedResults.Ok(new CustomerReturnRequestedResponse(request.RequestId, Replayed: true));
        }

        foreach (var line in lines)
        {
            var returnLine = returns.Lines.SingleOrDefault(candidate => candidate.OrderLineId == line.OrderLineId);
            var available = returnLine is null ? 0 : OperationsReturnActions.ReturnableQuantity(returnLine);

            if (line.Quantity > available)
            {
                return Rejected(available == 0
                    ? "One of these items can no longer be returned."
                    : $"Only {available} of one of these items can be returned.");
            }
        }

        try
        {
            var result = await new AuthoriseReturnRequestHandler(
                    new EfReturnEligibilityRepository(dbContext), new EfReturnsUnitOfWork(dbContext))
                .HandleAsync(
                    new AuthoriseReturnRequestCommand(
                        request.RequestId,
                        orderId,
                        lines.Select(line => new AuthoriseReturnRequestLine(line.OrderLineId, line.Quantity)).ToArray(),
                        timeProvider.GetUtcNow()),
                    cancellationToken);

            return TypedResults.Ok(new CustomerReturnRequestedResponse(request.RequestId, result.Replayed));
        }
        // A concurrent request took the same items, or the same request ID raced itself.
        catch (Exception exception) when (exception is ReturnQuantityNotEligibleException
                                              or ReturnRequestConflictException
                                              or InvalidOperationException)
        {
            return Rejected("Those items can no longer be returned.");
        }
    }

    private static Dictionary<string, string[]> Validate(CustomerReturnRequest request)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (request.RequestId == Guid.Empty)
        {
            errors["requestId"] = ["A request ID is required."];
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            errors["lines"] = ["Choose at least one item to return."];
        }
        else if (request.Lines.Count > MaxReturnLines)
        {
            errors["lines"] = [$"A return can include at most {MaxReturnLines} lines."];
        }
        else if (request.Lines.Any(line => line is null || line.OrderLineId == Guid.Empty || line.Quantity < 1))
        {
            errors["lines"] = ["Each line needs an order line and a quantity of at least 1."];
        }
        else if (request.Lines.Select(line => line!.OrderLineId).Distinct().Count() != request.Lines.Count)
        {
            errors["lines"] = ["Each order line can appear only once."];
        }

        return errors;
    }

    private static Conflict<CustomerReturnRejectedResponse> Rejected(string reason) =>
        TypedResults.Conflict(new CustomerReturnRejectedResponse(reason));

    internal static OrderOwner OwnerOf(ClaimsPrincipal user) =>
        new(user.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
            ?? throw new InvalidOperationException("Customer endpoints require an authenticated owner."));
}
