using System.Text.Json;
using Switchyard.Fulfilment.Application.Requests;
using Switchyard.Fulfilment.Application.Units;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.IntegrationContracts.Fulfilment;
using Switchyard.Messaging;

namespace Switchyard.Fulfilment.Application.Cancellations;

// Cancels a whole order while nothing has been prepared. Fulfilment owns the contested
// state, so the decision is taken here under the request lock; Ordering reacts to the event.
public sealed class CancelOrderFulfilmentHandler
{
    private readonly IFulfilmentRequestRepository _repository;
    private readonly IOutboxWriter _outboxWriter;

    public CancelOrderFulfilmentHandler(
        IFulfilmentRequestRepository repository,
        IOutboxWriter outboxWriter)
    {
        _repository =
            repository ??
            throw new ArgumentNullException(nameof(repository));

        _outboxWriter =
            outboxWriter ??
            throw new ArgumentNullException(nameof(outboxWriter));
    }

    public async Task<CancelFulfilmentResult> HandleAsync(
        CancelOrderFulfilmentCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        await using var transaction =
            await _repository.BeginTransactionAsync(
                cancellationToken);

        var request =
            await _repository.GetByOrderIdForUpdateAsync(
                command.OrderId,
                cancellationToken) ??
            throw new FulfilmentRequestNotFoundException(
                command.OrderId);

        var decision =
            request.CancelWholeOrder(
                command.CancellationId,
                command.RequestedAtUtc);

        if (!decision.Replayed)
        {
            // Staged before saving: the repository save flushes the outbox row with the request.
            if (decision.Outcome == FulfilmentCancellationOutcome.Accepted)
            {
                await _outboxWriter.AddAsync(
                    new IntegrationMessageEnvelope(
                        Guid.NewGuid(),
                        OrderFulfilmentCancelledV1.MessageType,
                        JsonSerializer.Serialize(
                            new OrderFulfilmentCancelledV1(
                                request.OrderId,
                                command.CancellationId,
                                command.RequestedAtUtc),
                            JsonSerializerOptions.Web),
                        command.RequestedAtUtc,
                        request.OrderId,
                        command.CancellationId),
                    cancellationToken);
            }

            await _repository.SaveAsync(
                request,
                cancellationToken);
        }

        await transaction.CommitAsync(
            cancellationToken);

        return new CancelFulfilmentResult(
            decision.Replayed,
            decision.Outcome,
            decision.RejectionReason);
    }
}

public sealed record CancelOrderFulfilmentCommand(
    Guid OrderId,
    Guid CancellationId,
    DateTimeOffset RequestedAtUtc);
