using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Api.Customer;

// What a customer is told about their order. Deliberately coarse: internal workflow states,
// provider outcomes and identifiers stay in Operations.
public enum CustomerOrderState
{
    Processing,
    Delayed,
    Confirmed,
    Shipped,
    Delivered,
    NotCompleted,
    Cancelled
}

public enum CustomerOrderProblem
{
    OutOfStock,
    PaymentDeclined,
    PaymentWindowExpired,
    Unknown
}

public sealed record ShipmentProgress(bool Dispatched, bool Delivered);

public static class CustomerOrderStatus
{
    public static (CustomerOrderState State, CustomerOrderProblem? Problem) Describe(
        OrderStatus status,
        OrderPlacementState? placementState,
        bool anyLineRejected,
        string? paymentFailureReason,
        IReadOnlyCollection<ShipmentProgress> shipments)
    {
        ArgumentNullException.ThrowIfNull(shipments);

        return status switch
        {
            OrderStatus.Cancelled => (CustomerOrderState.Cancelled, null),
            OrderStatus.Failed => (CustomerOrderState.NotCompleted, ProblemFor(anyLineRejected, paymentFailureReason)),
            OrderStatus.Confirmed when shipments.Count > 0 && shipments.All(shipment => shipment.Delivered) =>
                (CustomerOrderState.Delivered, null),
            OrderStatus.Confirmed when shipments.Any(shipment => shipment.Dispatched) =>
                (CustomerOrderState.Shipped, null),
            OrderStatus.Confirmed => (CustomerOrderState.Confirmed, null),
            // An operator is involved or the payment provider has not answered yet.
            _ when placementState is OrderPlacementState.NeedsAttention or OrderPlacementState.PaymentIndeterminate =>
                (CustomerOrderState.Delayed, null),
            _ => (CustomerOrderState.Processing, null)
        };
    }

    private static CustomerOrderProblem ProblemFor(bool anyLineRejected, string? paymentFailureReason)
    {
        if (anyLineRejected)
        {
            return CustomerOrderProblem.OutOfStock;
        }

        return paymentFailureReason switch
        {
            "Declined" => CustomerOrderProblem.PaymentDeclined,
            "ReservationExpired" or "ReservationValidityMissing" => CustomerOrderProblem.PaymentWindowExpired,
            _ => CustomerOrderProblem.Unknown
        };
    }
}
