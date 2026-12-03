using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Domain.Requests;

namespace Switchyard.Api.Tests;

public sealed class OperationsFulfilmentActionRulesTests
{
    private static readonly Guid LineId = Guid.NewGuid();
    private static readonly Guid UnitId = Guid.NewGuid();
    private static readonly Guid ShipmentId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewRequestCanOnlyBePrepared()
    {
        var actions = OperationsFulfilmentActions.Evaluate(View(prepared: 0, cancelled: 0));

        Assert.True(Single(actions, OperationsFulfilmentActionKind.Prepare).Enabled);
        Assert.Equal(
            "No prepared items are waiting to be packed.",
            Single(actions, OperationsFulfilmentActionKind.Pack).DisabledReason);
    }

    [Fact]
    public void CancelledQuantityIsNotPreparable()
    {
        var actions = OperationsFulfilmentActions.Evaluate(View(prepared: 1, cancelled: 1, units: [new(UnitId, null)]));

        Assert.Equal("Nothing left to prepare.", Single(actions, OperationsFulfilmentActionKind.Prepare).DisabledReason);
        Assert.True(Single(actions, OperationsFulfilmentActionKind.Pack).Enabled);
    }

    [Fact]
    public void ShipmentMovesFromDispatchToDeliver()
    {
        var packed = OperationsFulfilmentActions.Evaluate(
            View(prepared: 2, cancelled: 0, units: [new(UnitId, ShipmentId)], shipment: (null, null)));

        Assert.True(Single(packed, OperationsFulfilmentActionKind.Dispatch).Enabled);
        Assert.Equal("Not dispatched yet.", Single(packed, OperationsFulfilmentActionKind.Deliver).DisabledReason);
        Assert.Equal("No prepared items are waiting to be packed.", Single(packed, OperationsFulfilmentActionKind.Pack).DisabledReason);

        var dispatched = OperationsFulfilmentActions.Evaluate(
            View(prepared: 2, cancelled: 0, units: [new(UnitId, ShipmentId)], shipment: (Now, null)));

        Assert.Equal("Already dispatched.", Single(dispatched, OperationsFulfilmentActionKind.Dispatch).DisabledReason);
        Assert.True(Single(dispatched, OperationsFulfilmentActionKind.Deliver).Enabled);

        var delivered = OperationsFulfilmentActions.Evaluate(
            View(prepared: 2, cancelled: 0, units: [new(UnitId, ShipmentId)], shipment: (Now, Now.AddDays(1))));

        Assert.Equal("Already delivered.", Single(delivered, OperationsFulfilmentActionKind.Deliver).DisabledReason);
        Assert.All(delivered, action => Assert.False(action.Enabled));
    }

    private static OperationsFulfilmentAction Single(
        IReadOnlyList<OperationsFulfilmentAction> actions, OperationsFulfilmentActionKind kind) =>
        Assert.Single(actions, action => action.Kind == kind);

    private static OperationsFulfilmentView View(
        int prepared,
        int cancelled,
        OperationsFulfilmentUnit[]? units = null,
        (DateTimeOffset? Dispatched, DateTimeOffset? Delivered)? shipment = null) =>
        new(
            Guid.NewGuid(),
            FulfilmentRequestStatus.Pending,
            Now,
            Guid.NewGuid(),
            new OperationsFulfilmentCapture(FulfilmentPaymentCaptureStatus.NotRequested, null, null, null, null),
            [new OperationsFulfilmentLine(LineId, "BIKE-001", "Road Bike", 2, prepared, cancelled)],
            shipment is { } value
                ? [new OperationsFulfilmentShipment(ShipmentId, 2, Now, value.Dispatched, value.Delivered)]
                : [],
            [],
            units ?? []);
}
