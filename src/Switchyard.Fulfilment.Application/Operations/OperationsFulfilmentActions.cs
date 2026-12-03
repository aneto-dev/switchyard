namespace Switchyard.Fulfilment.Application.Operations;

public enum OperationsFulfilmentActionKind
{
    Prepare,
    Pack,
    Dispatch,
    Deliver
}

// An action an operator could take now, or the reason they cannot. The commands enforce the same
// rules; this exists so the UI can explain a disabled button instead of failing on click.
public sealed record OperationsFulfilmentAction(
    OperationsFulfilmentActionKind Kind,
    Guid? ShipmentId,
    bool Enabled,
    string? DisabledReason);

public static class OperationsFulfilmentActions
{
    public static IReadOnlyList<OperationsFulfilmentAction> Evaluate(OperationsFulfilmentView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var actions = new List<OperationsFulfilmentAction>
        {
            RemainingToPrepare(view).Count > 0
                ? Enabled(OperationsFulfilmentActionKind.Prepare)
                : Disabled(OperationsFulfilmentActionKind.Prepare, "Nothing left to prepare."),
            UnpackedUnitIds(view).Count > 0
                ? Enabled(OperationsFulfilmentActionKind.Pack)
                : Disabled(OperationsFulfilmentActionKind.Pack, "No prepared items are waiting to be packed.")
        };

        foreach (var shipment in view.Shipments)
        {
            actions.Add(shipment.DispatchedAtUtc is null
                ? Enabled(OperationsFulfilmentActionKind.Dispatch, shipment.ShipmentId)
                : Disabled(OperationsFulfilmentActionKind.Dispatch, "Already dispatched.", shipment.ShipmentId));

            actions.Add((shipment.DispatchedAtUtc, shipment.DeliveredAtUtc) switch
            {
                (null, _) => Disabled(OperationsFulfilmentActionKind.Deliver, "Not dispatched yet.", shipment.ShipmentId),
                (_, not null) => Disabled(OperationsFulfilmentActionKind.Deliver, "Already delivered.", shipment.ShipmentId),
                _ => Enabled(OperationsFulfilmentActionKind.Deliver, shipment.ShipmentId)
            });
        }

        return actions;
    }

    // Quantity per order line that is neither prepared nor cancelled.
    public static IReadOnlyList<(Guid OrderLineId, int Quantity)> RemainingToPrepare(OperationsFulfilmentView view) =>
        view.Lines
            .Select(line => (line.OrderLineId, Quantity: line.Quantity - line.PreparedQuantity - line.CancelledQuantity))
            .Where(line => line.Quantity > 0)
            .ToArray();

    public static IReadOnlyList<Guid> UnpackedUnitIds(OperationsFulfilmentView view) =>
        view.Units.Where(unit => unit.ShipmentId is null).Select(unit => unit.UnitId).ToArray();

    private static OperationsFulfilmentAction Enabled(OperationsFulfilmentActionKind kind, Guid? shipmentId = null) =>
        new(kind, shipmentId, Enabled: true, DisabledReason: null);

    private static OperationsFulfilmentAction Disabled(
        OperationsFulfilmentActionKind kind, string reason, Guid? shipmentId = null) =>
        new(kind, shipmentId, Enabled: false, reason);
}
