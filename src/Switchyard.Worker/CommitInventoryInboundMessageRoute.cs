using System.Text.Json;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.Inventory.Application.Reservations;
using Switchyard.Inventory.Infrastructure.Persistence;
using Switchyard.Messaging;

namespace Switchyard.Worker;

public sealed class CommitInventoryInboundMessageRoute : IInventoryInboundMessageRoute
{
    private readonly TimeProvider _timeProvider;

    public CommitInventoryInboundMessageRoute(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public string MessageType => CommitInventoryReservationV1.MessageType;

    public async Task HandleAsync(
        InventoryDbContext dbContext, IntegrationMessageEnvelope message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(message);

        CommitInventoryReservationV1 command;

        try
        {
            command = JsonSerializer.Deserialize<CommitInventoryReservationV1>(message.PayloadJson, JsonSerializerOptions.Web)
                      ?? throw new JsonException("Commit inventory payload is empty.");
        }
        catch (JsonException exception)
        {
            throw new NonRetryableIntegrationMessageException(
                $"Commit inventory payload is invalid: {exception.Message}");
        }

        if (command.RequestId == Guid.Empty || command.OrderId == Guid.Empty || command.ReservationId == Guid.Empty ||
            message.CorrelationId != command.OrderId)
        {
            throw new NonRetryableIntegrationMessageException(
                "Commit inventory envelope does not match its payload identities.");
        }

        CommitInventoryReservationResult result;

        try
        {
            result = await new CommitInventoryReservationHandler(
                    new EfInventoryReservationLifecycleStore(dbContext), _timeProvider)
                .HandleAsync(
                    new CommitInventoryReservationCommand(command.RequestId, command.OrderId, command.ReservationId),
                    cancellationToken);
        }
        catch (InventoryReservationCommitConflictException exception)
        {
            throw new NonRetryableIntegrationMessageException(exception.Message);
        }

        // Ordering only confirms against live reservations, so a released, expired or missing one
        // means the two contexts disagree. Retrying cannot fix that; it needs an operator.
        switch (result.Outcome)
        {
            case CommitInventoryOutcome.Committed:
            case CommitInventoryOutcome.AlreadyCommitted:
                return;
            case CommitInventoryOutcome.NotFound:
                throw new NonRetryableIntegrationMessageException(
                    $"Inventory reservation '{command.ReservationId}' does not exist.");
            case CommitInventoryOutcome.AlreadyReleased:
            case CommitInventoryOutcome.AlreadyExpired:
                throw new NonRetryableIntegrationMessageException(
                    $"Inventory reservation '{command.ReservationId}' for confirmed order '{command.OrderId}' " +
                    $"is no longer held ({result.Outcome}).");
            default:
                throw new InvalidOperationException("Inventory commit returned an unknown outcome.");
        }
    }
}
