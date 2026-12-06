using Switchyard.Inventory.Application.Ports;

namespace Switchyard.Inventory.Application.Reservations;

public sealed record DispatchedStockLine(string SkuCode, int Quantity);

public sealed record RecordShipmentDispatchCommand(
    Guid OrderId,
    Guid ShipmentId,
    IReadOnlyList<DispatchedStockLine> Lines,
    DateTimeOffset DispatchedAtUtc);

public sealed record RecordShipmentDispatchResult(bool Replayed);

// The shipment does not match what Inventory holds for the order: more than was reserved left the
// warehouse, or the same shipment was reported with different lines. Retrying cannot fix either.
public sealed class InventoryDispatchMismatchException : Exception
{
    public InventoryDispatchMismatchException(string message)
        : base(message)
    {
    }
}

// Stock leaves Inventory when Fulfilment dispatches it: the shipped quantity comes off both on-hand
// and reserved stock, and is recorded against the order's reservations.
public sealed class RecordShipmentDispatchHandler
{
    private readonly IInventoryReservationLifecycleStore _lifecycleStore;

    public RecordShipmentDispatchHandler(IInventoryReservationLifecycleStore lifecycleStore)
    {
        _lifecycleStore = lifecycleStore ?? throw new ArgumentNullException(nameof(lifecycleStore));
    }

    public async Task<RecordShipmentDispatchResult> HandleAsync(
        RecordShipmentDispatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Lines);

        if (command.OrderId == Guid.Empty || command.ShipmentId == Guid.Empty || command.DispatchedAtUtc == default)
        {
            throw new ArgumentException("Dispatch requires order and shipment identities and a time.", nameof(command));
        }

        if (command.Lines.Count == 0 ||
            command.Lines.Any(line => line is null || string.IsNullOrWhiteSpace(line.SkuCode) || line.Quantity <= 0))
        {
            throw new ArgumentException("Dispatch requires positive quantities for named SKUs.", nameof(command));
        }

        // Several order lines can share a SKU; Inventory holds stock per SKU.
        var lines = command.Lines
            .GroupBy(line => line.SkuCode.Trim(), StringComparer.Ordinal)
            .Select(group => new DispatchedStockLine(group.Key, checked(group.Sum(line => line.Quantity))))
            .OrderBy(line => line.SkuCode, StringComparer.Ordinal)
            .ToArray();

        var applied = await _lifecycleStore.RecordDispatchAsync(
            command.OrderId, command.ShipmentId, lines, command.DispatchedAtUtc, cancellationToken);

        return new RecordShipmentDispatchResult(Replayed: !applied);
    }
}
