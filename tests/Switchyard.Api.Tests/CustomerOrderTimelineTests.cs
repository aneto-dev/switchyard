using Switchyard.Api.Customer;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.IntegrationContracts.Ordering;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Ordering.Application.Operations;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Application.Refunds;
using Switchyard.Returns.Domain.Eligibility;

namespace Switchyard.Api.Tests;

public sealed class CustomerOrderTimelineTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid LineId = Guid.NewGuid();

    [Fact]
    public void FollowsAnOrderFromCheckoutToConfirmation()
    {
        Assert.Equal(
            ["OrderPlaced Done 0", "StockReserved InProgress"],
            Describe(Order(OrderStatus.Pending)));

        Assert.Equal(
            ["OrderPlaced Done 0", "StockReserved Done 1", "PaymentAuthorised InProgress"],
            Describe(Order(OrderStatus.Pending, sent: [(AuthorisePaymentV1.MessageType, 1)])));

        Assert.Equal(
            ["OrderPlaced Done 0", "StockReserved Done 1", "PaymentAuthorised Done 2", "OrderConfirmed InProgress"],
            Describe(Order(
                OrderStatus.Pending, payment: PaymentAuthorisationOutcome.Authorised,
                sent: [(AuthorisePaymentV1.MessageType, 1)])));

        Assert.Equal(
            [.. Placed, "Packed InProgress"],
            Describe(Confirmed()));
    }

    [Theory]
    [InlineData(PaymentAuthorisationOutcome.Indeterminate, "PaymentAuthorised InProgress")]
    [InlineData(PaymentAuthorisationOutcome.NeedsAttention, "PaymentAuthorised Waiting")]
    public void AnUnansweredPaymentIsNotReportedAsFailed(PaymentAuthorisationOutcome outcome, string expected) =>
        Assert.Equal(
            expected,
            Describe(Order(OrderStatus.Pending, payment: outcome, sent: [(AuthorisePaymentV1.MessageType, 1)])).Last());

    [Fact]
    public void ExplainsWhyAnOrderWasNotCompleted()
    {
        Assert.Equal(
            ["OrderPlaced Done 0", "StockReserved Problem", "OrderNotCompleted Problem 9"],
            Describe(Order(OrderStatus.Failed, reservation: OrderPlacementLineState.Rejected)));

        var declined = Order(
            OrderStatus.Failed, payment: PaymentAuthorisationOutcome.Failed,
            sent: [(AuthorisePaymentV1.MessageType, 1), (ReleaseInventoryReservationV1.MessageType, 3)]);

        string[] expected =
        [
            "OrderPlaced Done 0", "StockReserved Done 1", "PaymentAuthorised Problem 2", "StockReleaseRequested Done 3"
        ];

        Assert.Equal([.. expected, "OrderNotCompleted Problem 9"], Describe(declined));
        // Ordering is still waiting to hear that the stock was released.
        Assert.Equal(
            [.. expected, "OrderNotCompleted InProgress"],
            Describe(declined with { Status = OrderStatus.Pending }));
    }

    [Fact]
    public void FollowsFulfilmentAndTakesPaymentOnDispatch()
    {
        Assert.Equal([.. Placed, "Packed Waiting"], Describe(Confirmed(), Fulfilment()));

        Assert.Equal(
            [.. Placed, "Packed Done 10", "Dispatched Waiting"],
            Describe(Confirmed(), Fulfilment(shipments: [Shipment(2, 10)])));

        Assert.Equal(
            [.. Placed, "Packed Done 10", "Dispatched Done 11", "Delivered Waiting", "PaymentTaken InProgress"],
            Describe(Confirmed(), Fulfilment(FulfilmentPaymentCaptureStatus.Pending, [Shipment(2, 10, 11)])));

        // In the order things happened, whichever service they happened in.
        Assert.Equal(
            [.. Placed, "Packed Done 10", "Dispatched Done 11", "PaymentTaken Done 12", "Delivered Done 20"],
            Describe(Confirmed(), Fulfilment(FulfilmentPaymentCaptureStatus.Captured, [Shipment(2, 10, 11, 20)])));

        // Part of the order still needs packing.
        Assert.Equal(
            "Packed Waiting",
            Describe(Confirmed(), Fulfilment(shipments: [Shipment(1, 10, 11, 20)])).Last());
    }

    [Fact]
    public void ACancellationShowsWhatIsBeingUndone()
    {
        var cancelled = Fulfilment() with
        {
            Status = FulfilmentRequestStatus.Cancelled,
            Cancellations = [new(Guid.NewGuid(), FulfilmentCancellationOutcome.Accepted, null, 2, At(5))]
        };

        // Fulfilment has accepted it and Ordering has not heard yet.
        Assert.Equal(
            [.. Placed, "OrderCancelled Done 5", "StockReleaseRequested InProgress", "PaymentReleaseRequested InProgress"],
            Describe(Confirmed(), cancelled));

        Assert.Equal(
            [.. Placed, "OrderCancelled Done 5", "StockReleaseRequested Done 6", "PaymentReleaseRequested Done 6"],
            Describe(
                Confirmed(OrderStatus.Cancelled, (ReleaseInventoryReservationV1.MessageType, 6), (VoidPaymentV1.MessageType, 6)),
                cancelled));
    }

    [Fact]
    public void FollowsAReturnToItsRefund()
    {
        var delivered = Fulfilment(FulfilmentPaymentCaptureStatus.Captured, [Shipment(2, 10, 11, 20)]);

        Assert.Equal(
            ["ReturnRequested Done 30", "ReturnReceived Waiting"],
            Describe(Confirmed(), delivered, Return(received: 0)).TakeLast(2));

        Assert.Equal(
            ["ReturnRequested Done 30", "ReturnReceived Done 31", "Refunded InProgress"],
            Describe(Confirmed(), delivered, Return(received: 2, ReturnRefundStatus.Pending)).TakeLast(3));

        Assert.Equal(
            ["ReturnRequested Done 30", "ReturnReceived Done 31", "Refunded Done 32"],
            Describe(Confirmed(), delivered, Return(received: 2, ReturnRefundStatus.Succeeded)).TakeLast(3));
    }

    private static readonly string[] Placed =
        ["OrderPlaced Done 0", "StockReserved Done 1", "PaymentAuthorised Done 2", "OrderConfirmed Done 3"];

    private static DateTimeOffset At(int minutes) => Start.AddMinutes(minutes);

    private static string[] Describe(
        OperationsOrderDetail order, OperationsFulfilmentView? fulfilment = null, OperationsReturnsView? returns = null) =>
        CustomerOrderTimeline.Build(order, fulfilment, returns)
                             .Select(entry => entry.OccurredAtUtc is { } at
                                         ? $"{entry.Step} {entry.Status} {(at - Start).TotalMinutes}"
                                         : $"{entry.Step} {entry.Status}")
                             .ToArray();

    private static OperationsOrderDetail Confirmed(
        OrderStatus status = OrderStatus.Confirmed, params (string Type, int At)[] sent) =>
        Order(
            status, payment: PaymentAuthorisationOutcome.Authorised,
            sent: [(AuthorisePaymentV1.MessageType, 1), (OrderConfirmedV1.MessageType, 3), .. sent]);

    private static OperationsOrderDetail Order(
        OrderStatus status, OrderPlacementLineState reservation = OrderPlacementLineState.Reserved,
        PaymentAuthorisationOutcome? payment = null, params (string Type, int At)[] sent) =>
        new(
            Guid.NewGuid(), "SW-00100000", status, 20m, "GBP", Start,
            new(OrderPlacementState.Started, Start, At(9), null),
            payment is { } outcome
                ? new(outcome, Guid.NewGuid(), null, 20m, "GBP", null, null, null, At(2), At(2))
                : null,
            [new(LineId, "PUMP-001", "Pump", 2, 10m, 20m, "GBP", reservation, null, null, null)],
            sent.Select(message => new OperationsOrderMessage(
                            Guid.NewGuid(), message.Type, At(message.At), null, 0, null, At(message.At), null))
                .ToArray());

    private static OperationsFulfilmentView Fulfilment(
        FulfilmentPaymentCaptureStatus capture = FulfilmentPaymentCaptureStatus.NotRequested,
        IReadOnlyList<OperationsFulfilmentShipment>? shipments = null) =>
        new(
            Guid.NewGuid(), FulfilmentRequestStatus.Pending, At(3), Guid.NewGuid(),
            new(capture, null, At(11), null, capture == FulfilmentPaymentCaptureStatus.Captured ? At(12) : null),
            [new(LineId, "PUMP-001", "Pump", 2, 0, 0)], shipments ?? [], [], []);

    private static OperationsFulfilmentShipment Shipment(int quantity, int created, int? dispatched = null, int? delivered = null) =>
        new(
            Guid.NewGuid(), quantity, At(created), dispatched is { } sent ? At(sent) : null,
            delivered is { } arrived ? At(arrived) : null);

    private static OperationsReturnsView Return(int received, ReturnRefundStatus? refund = null) =>
        new(
            Guid.NewGuid(),
            [new(LineId, 2, 2 - received, received)],
            [
                new(
                    Guid.NewGuid(), ReturnRequestStatus.Authorised, 2, At(30),
                    received == 0
                        ? []
                        : [new(
                            Guid.NewGuid(), received, At(31),
                            refund is { } status ? new(status, 20m, "GBP", null, At(31), At(32)) : null)],
                    [new(LineId, 2, received)])
            ]);
}
