using Switchyard.Inventory.Application.Ports;

namespace Switchyard.Inventory.Application.Reservations;

public enum CommitInventoryOutcome
{
    Committed,
    AlreadyCommitted,
    NotFound,
    AlreadyReleased,
    AlreadyExpired
}

public sealed record CommitInventoryReservationCommand(Guid RequestId, Guid OrderId, Guid ReservationId);

public sealed record CommitInventoryReservationResult(
    CommitInventoryOutcome Outcome,
    DateTimeOffset? CommittedAtUtc);

public sealed class InventoryReservationCommitConflictException : Exception
{
    public InventoryReservationCommitConflictException(Guid reservationId)
        : base($"Commit for reservation '{reservationId}' does not match the stored request and order.")
    {
        ReservationId = reservationId;
    }

    public Guid ReservationId { get; }
}

public sealed class CommitInventoryReservationHandler
{
    private readonly IInventoryReservationLifecycleStore _lifecycleStore;
    private readonly TimeProvider _timeProvider;

    public CommitInventoryReservationHandler(
        IInventoryReservationLifecycleStore lifecycleStore, TimeProvider timeProvider)
    {
        _lifecycleStore = lifecycleStore ?? throw new ArgumentNullException(nameof(lifecycleStore));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public Task<CommitInventoryReservationResult> HandleAsync(
        CommitInventoryReservationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.RequestId == Guid.Empty || command.OrderId == Guid.Empty || command.ReservationId == Guid.Empty)
        {
            throw new ArgumentException("Commit requires request, order and reservation identities.", nameof(command));
        }

        return _lifecycleStore.CommitAsync(
            command.RequestId,
            command.OrderId,
            command.ReservationId,
            _timeProvider.GetUtcNow(),
            cancellationToken);
    }
}
