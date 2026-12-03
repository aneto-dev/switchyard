using Switchyard.Inventory.Application.Reservations;
using Switchyard.Inventory.Domain.Reservations;

namespace Switchyard.Inventory.Application.Ports;

public interface IInventoryReservationLifecycleStore
{
    Task<InventoryReservationReleaseDecision> ReleaseAsync(
        Guid requestId,
        Guid orderId,
        Guid reservationId,
        StockReservationReleaseReason reason,
        DateTimeOffset releasedAtUtc,
        CancellationToken cancellationToken);

    // Marks a reservation as belonging to a confirmed order. Committed reservations are never
    // expired; releasing one stays possible for cancellations after confirmation.
    Task<CommitInventoryReservationResult> CommitAsync(
        Guid requestId,
        Guid orderId,
        Guid reservationId,
        DateTimeOffset committedAtUtc,
        CancellationToken cancellationToken);

    // Takes dispatched stock off on-hand and reserved quantities and records it against the order's
    // live reservations, oldest first. Returns false when this shipment was already recorded.
    Task<bool> RecordDispatchAsync(
        Guid orderId,
        Guid shipmentId,
        IReadOnlyList<DispatchedStockLine> lines,
        DateTimeOffset dispatchedAtUtc,
        CancellationToken cancellationToken);

    Task<int> ExpireAsync(
        DateTimeOffset expiredAtUtc,
        int batchSize,
        CancellationToken cancellationToken);
}
