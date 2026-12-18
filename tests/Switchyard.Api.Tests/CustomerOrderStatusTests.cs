using Switchyard.Api.Customer;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Api.Tests;

public sealed class CustomerOrderStatusTests
{
    private static readonly ShipmentProgress Created = new(Dispatched: false, Delivered: false);
    private static readonly ShipmentProgress Dispatched = new(Dispatched: true, Delivered: false);
    private static readonly ShipmentProgress Delivered = new(Dispatched: true, Delivered: true);

    [Fact]
    public void PendingOrdersAreProcessingUnlessPlacementIsStuck()
    {
        Assert.Equal(CustomerOrderState.Processing, Describe(OrderStatus.Pending, OrderPlacementState.AwaitingInventory).State);
        Assert.Equal(CustomerOrderState.Processing, Describe(OrderStatus.Pending, OrderPlacementState.CompensatingInventory).State);
        Assert.Equal(CustomerOrderState.Delayed, Describe(OrderStatus.Pending, OrderPlacementState.PaymentIndeterminate).State);
        Assert.Equal(CustomerOrderState.Delayed, Describe(OrderStatus.Pending, OrderPlacementState.NeedsAttention).State);
    }

    [Fact]
    public void ConfirmedOrdersFollowTheirShipments()
    {
        Assert.Equal(CustomerOrderState.Confirmed, Describe(OrderStatus.Confirmed, shipments: []).State);
        Assert.Equal(CustomerOrderState.Confirmed, Describe(OrderStatus.Confirmed, shipments: [Created]).State);
        Assert.Equal(CustomerOrderState.Shipped, Describe(OrderStatus.Confirmed, shipments: [Dispatched]).State);
        // Delivered only once every shipment has arrived.
        Assert.Equal(CustomerOrderState.Shipped, Describe(OrderStatus.Confirmed, shipments: [Delivered, Dispatched]).State);
        Assert.Equal(CustomerOrderState.Delivered, Describe(OrderStatus.Confirmed, shipments: [Delivered, Delivered]).State);
    }

    [Fact]
    public void CancelledOrdersAreCancelled()
    {
        Assert.Equal(CustomerOrderState.Cancelled, Describe(OrderStatus.Cancelled, OrderPlacementState.Cancelled).State);
        Assert.Null(Describe(OrderStatus.Cancelled, OrderPlacementState.Cancelled).Problem);
    }

    [Theory]
    [InlineData(true, null, CustomerOrderProblem.OutOfStock)]
    [InlineData(true, "Declined", CustomerOrderProblem.OutOfStock)]
    [InlineData(false, "Declined", CustomerOrderProblem.PaymentDeclined)]
    [InlineData(false, "ReservationExpired", CustomerOrderProblem.PaymentWindowExpired)]
    [InlineData(false, "ReservationValidityMissing", CustomerOrderProblem.PaymentWindowExpired)]
    [InlineData(false, null, CustomerOrderProblem.Unknown)]
    public void FailedOrdersExplainWhy(bool anyLineRejected, string? paymentFailureReason, CustomerOrderProblem expected)
    {
        var (state, problem) = CustomerOrderStatus.Describe(
            OrderStatus.Failed, OrderPlacementState.Failed, anyLineRejected, paymentFailureReason, []);

        Assert.Equal(CustomerOrderState.NotCompleted, state);
        Assert.Equal(expected, problem);
    }

    private static (CustomerOrderState State, CustomerOrderProblem? Problem) Describe(
        OrderStatus status,
        OrderPlacementState? placement = null,
        ShipmentProgress[]? shipments = null) =>
        CustomerOrderStatus.Describe(status, placement, anyLineRejected: false, paymentFailureReason: null, shipments ?? []);
}
