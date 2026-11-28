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

    Task<int> ExpireAsync(
        DateTimeOffset expiredAtUtc,
        int batchSize,
        CancellationToken cancellationToken);
}
