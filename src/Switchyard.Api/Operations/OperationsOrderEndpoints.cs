using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Api.Access;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Ordering.Application.Operations;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;
using Switchyard.Returns.Application.Operations;

namespace Switchyard.Api.Operations;

public static class OperationsOrderEndpoints
{
    private const int MaxOrderNumberLength = 32;
    private const string ViewOnlyReason = "Your role can view orders but not act on them.";

    public static IEndpointRouteBuilder MapOperationsOrderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("/api/operations/orders")
                             .WithTags("Operations")
                             .RequireAuthorization(OperationsAccess.ReadPolicy);

        group.MapGet(string.Empty, ListOrdersAsync)
             .WithName("ListOperationsOrders");

        group.MapGet("/{orderId:guid}", GetOrderAsync)
             .WithName("GetOperationsOrder");

        group.MapGet("/{orderId:guid}/fulfilment", GetFulfilmentAsync)
             .WithName("GetOperationsOrderFulfilment");

        group.MapGet("/{orderId:guid}/returns", GetReturnsAsync)
             .WithName("GetOperationsOrderReturns");

        return endpoints;
    }

    private static async Task<Results<Ok<OperationsOrderSummaryResponse[]>, ValidationProblem>> ListOrdersAsync(
        string? status, string? placementState, string? orderNumber, int? limit, IOperationsOrderQueries queries,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var statusFilter = ParseFilter<OrderStatus>(status, "status", "Status", errors);
        var placementFilter = ParseFilter<OrderPlacementState>(placementState, "placementState", "Placement state", errors);

        if (orderNumber is not null && orderNumber.Trim().Length > MaxOrderNumberLength)
        {
            errors["orderNumber"] = [$"Order number cannot exceed {MaxOrderNumberLength} characters."];
        }

        var resolvedLimit = limit ?? OperationsOrderListFilter.DefaultLimit;

        if (resolvedLimit is < 1 or > OperationsOrderListFilter.MaxLimit)
        {
            errors["limit"] = [$"Limit must be between 1 and {OperationsOrderListFilter.MaxLimit}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var orders = await queries.ListRecentAsync(
            new OperationsOrderListFilter(statusFilter, orderNumber, resolvedLimit, placementFilter),
            cancellationToken);

        var response = orders.Select(order => new OperationsOrderSummaryResponse(
                                 order.OrderId,
                                 order.OrderNumber,
                                 order.Status.ToString(),
                                 order.PlacementState?.ToString(),
                                 order.TotalAmount,
                                 order.Currency,
                                 order.LineCount,
                                 order.CreatedAtUtc,
                                 order.PlacementUpdatedAtUtc,
                                 order.UndeliveredMessageCount))
                             .ToArray();

        return TypedResults.Ok(response);
    }

    // Read from Fulfilment's own tables. 404 means Fulfilment has not accepted the order yet,
    // which is normal until the order is confirmed.
    private static async Task<Results<Ok<OperationsFulfilmentResponse>, NotFound>> GetFulfilmentAsync(
        Guid orderId, ClaimsPrincipal user, IOperationsFulfilmentQueries queries, CancellationToken cancellationToken)
    {
        var fulfilment = await queries.GetByOrderIdAsync(orderId, cancellationToken);

        if (fulfilment is null)
        {
            return TypedResults.NotFound();
        }

        var canAct = user.IsInRole(OperationsRoles.Agent);

        return TypedResults.Ok(new OperationsFulfilmentResponse(
            fulfilment.OrderId,
            fulfilment.Status.ToString(),
            fulfilment.ConfirmedAtUtc,
            fulfilment.PaymentId,
            new OperationsFulfilmentCaptureResponse(
                fulfilment.Capture.Status.ToString(),
                fulfilment.Capture.RequestId,
                fulfilment.Capture.RequestedAtUtc,
                fulfilment.Capture.ProviderReference,
                fulfilment.Capture.ResolvedAtUtc),
            fulfilment.Lines.Select(line => new OperationsFulfilmentLineResponse(
                                line.OrderLineId,
                                line.SkuCode,
                                line.ProductName,
                                line.Quantity,
                                line.PreparedQuantity,
                                line.CancelledQuantity))
                            .ToArray(),
            fulfilment.Shipments.Select(shipment => new OperationsFulfilmentShipmentResponse(
                                    shipment.ShipmentId,
                                    shipment.ItemQuantity,
                                    shipment.CreatedAtUtc,
                                    shipment.DispatchedAtUtc,
                                    shipment.DeliveredAtUtc))
                                .ToArray(),
            fulfilment.Cancellations.Select(cancellation => new OperationsFulfilmentCancellationResponse(
                                        cancellation.CancellationId,
                                        cancellation.Outcome.ToString(),
                                        cancellation.RejectionReason?.ToString(),
                                        cancellation.Quantity,
                                        cancellation.RequestedAtUtc))
                                    .ToArray(),
            fulfilment.Actions.Select(action => new OperationsFulfilmentActionResponse(
                                  action.Kind.ToString(),
                                  action.ShipmentId,
                                  canAct && action.Enabled,
                                  canAct ? action.DisabledReason : ViewOnlyReason))
                              .ToArray()));
    }

    // Read from Returns' own tables. 404 means no shipment for the order has been delivered yet.
    private static async Task<Results<Ok<OperationsReturnsResponse>, NotFound>> GetReturnsAsync(
        Guid orderId, ClaimsPrincipal user, IOperationsReturnsQueries queries, CancellationToken cancellationToken)
    {
        var returns = await queries.GetByOrderIdAsync(orderId, cancellationToken);

        if (returns is null)
        {
            return TypedResults.NotFound();
        }

        var canAct = user.IsInRole(OperationsRoles.Agent);

        return TypedResults.Ok(new OperationsReturnsResponse(
            returns.OrderId,
            returns.Lines.Select(line => new OperationsReturnLineResponse(
                             line.OrderLineId,
                             line.DeliveredQuantity,
                             line.AuthorisedReturnQuantity,
                             line.ReturnedQuantity))
                         .ToArray(),
            returns.Requests.Select(request => new OperationsReturnRequestResponse(
                                request.ReturnRequestId,
                                request.Status.ToString(),
                                request.Quantity,
                                request.RequestedAtUtc,
                                request.Receipts.Select(receipt => new OperationsReturnReceiptResponse(
                                                    receipt.ReturnReceiptId,
                                                    receipt.Quantity,
                                                    receipt.ReceivedAtUtc,
                                                    receipt.Refund is null
                                                        ? null
                                                        : new OperationsReturnRefundResponse(
                                                            receipt.Refund.Status.ToString(),
                                                            receipt.Refund.Amount,
                                                            receipt.Refund.Currency,
                                                            receipt.Refund.ProviderReference,
                                                            receipt.Refund.RequestedAtUtc,
                                                            receipt.Refund.UpdatedAtUtc)))
                                                .ToArray(),
                                request.Lines.Select(line => new OperationsReturnRequestLineResponse(
                                                 line.OrderLineId,
                                                 line.Quantity,
                                                 line.ReceivedQuantity))
                                             .ToArray()))
                            .ToArray(),
            returns.Actions.Select(action => new OperationsReturnActionResponse(
                               action.Kind.ToString(),
                               action.OrderLineId,
                               action.ReturnRequestId,
                               action.Quantity,
                               canAct && action.Enabled,
                               canAct ? action.DisabledReason : ViewOnlyReason))
                           .ToArray()));
    }

    private static async Task<Results<Ok<OperationsOrderDetailResponse>, NotFound>> GetOrderAsync(
        Guid orderId, IOperationsOrderQueries queries, CancellationToken cancellationToken)
    {
        var order = await queries.GetAsync(orderId, cancellationToken);

        if (order is null)
        {
            return TypedResults.NotFound();
        }

        var placement = order.Placement is null
            ? null
            : new OperationsOrderPlacementResponse(
                order.Placement.State.ToString(),
                order.Placement.StartedAtUtc,
                order.Placement.UpdatedAtUtc,
                order.Placement.PaymentAuthorisationRequestId);

        var payment = order.Payment is null
            ? null
            : new OperationsOrderPaymentResponse(
                order.Payment.Outcome.ToString(),
                order.Payment.RequestId,
                order.Payment.PaymentId,
                order.Payment.Amount,
                order.Payment.Currency,
                order.Payment.ProviderReference,
                order.Payment.Reason,
                order.Payment.ReconciliationAttemptCount,
                order.Payment.OutcomeAtUtc,
                order.Payment.RecordedAtUtc);

        var lines = order.Lines.Select(line => new OperationsOrderLineResponse(
                                    line.OrderLineId,
                                    line.SkuCode,
                                    line.ProductName,
                                    line.Quantity,
                                    line.UnitPriceAmount,
                                    line.LineTotalAmount,
                                    line.Currency,
                                    line.ReservationState?.ToString(),
                                    line.ReservationRequestId,
                                    line.ReservationId,
                                    line.ReservationExpiresAtUtc))
                         .ToArray();

        return TypedResults.Ok(new OperationsOrderDetailResponse(
            order.OrderId,
            order.OrderNumber,
            order.Status.ToString(),
            order.TotalAmount,
            order.Currency,
            order.CreatedAtUtc,
            placement,
            payment,
            lines,
            order.Messages.Select(message => new OperationsOrderMessageResponse(
                                  message.MessageId,
                                  message.MessageType,
                                  Delivery(message),
                                  message.OccurredAtUtc,
                                  message.PublishedAtUtc,
                                  message.DeliveryAttemptCount,
                                  message.LastAttemptAtUtc,
                                  message.PublishedAtUtc is null ? message.AvailableAtUtc : null,
                                  message.LastError))
                          .ToArray()));
    }

    private static string Delivery(OperationsOrderMessage message) => message switch
    {
        { PublishedAtUtc: not null } => "Published",
        { DeliveryAttemptCount: > 0 } => "Retrying",
        _ => "Pending"
    };

    // Matches names only: Enum.TryParse would also accept numbers and comma-separated flags.
    private static TEnum? ParseFilter<TEnum>(
        string? value, string field, string label, Dictionary<string, string[]> errors)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var name = Enum.GetNames<TEnum>()
                       .FirstOrDefault(candidate => string.Equals(
                           candidate, value.Trim(), StringComparison.OrdinalIgnoreCase));

        if (name is null)
        {
            errors[field] = [$"{label} must be one of: {string.Join(", ", Enum.GetNames<TEnum>())}."];
            return null;
        }

        return Enum.Parse<TEnum>(name);
    }
}
