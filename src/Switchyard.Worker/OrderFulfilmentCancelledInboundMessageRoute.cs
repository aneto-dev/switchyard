using System.Text.Json;
using Switchyard.IntegrationContracts.Fulfilment;
using Switchyard.Messaging;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Infrastructure.Persistence;

namespace Switchyard.Worker;

public sealed class OrderFulfilmentCancelledInboundMessageRoute :
    IOrderingInboundMessageRoute
{
    private readonly TimeProvider _timeProvider;

    public OrderFulfilmentCancelledInboundMessageRoute(
        TimeProvider timeProvider)
    {
        _timeProvider =
            timeProvider ??
            throw new ArgumentNullException(nameof(timeProvider));
    }

    public string MessageType =>
        OrderFulfilmentCancelledV1.MessageType;

    public async Task HandleAsync(
        OrderingDbContext dbContext,
        IntegrationMessageEnvelope message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(message);

        OrderFulfilmentCancelledV1 cancelled;

        try
        {
            cancelled =
                JsonSerializer.Deserialize<OrderFulfilmentCancelledV1>(
                    message.PayloadJson,
                    JsonSerializerOptions.Web) ??
                throw new JsonException(
                    "Order fulfilment cancelled payload is empty.");
        }
        catch (JsonException exception)
        {
            throw new NonRetryableIntegrationMessageException(
                $"Order fulfilment cancelled payload is invalid: {exception.Message}");
        }

        if (cancelled.OrderId == Guid.Empty ||
            cancelled.CancellationId == Guid.Empty ||
            cancelled.CancelledAtUtc == default)
        {
            throw new NonRetryableIntegrationMessageException(
                "Order fulfilment cancelled event contains invalid required fields.");
        }

        if (message.CorrelationId != cancelled.OrderId)
        {
            throw new NonRetryableIntegrationMessageException(
                "Order fulfilment cancelled correlation ID must match the order ID.");
        }

        var handler =
            new OrderCancellationHandler(
                new EfOrderRepository(dbContext),
                new EfOrderPlacementProcessRepository(dbContext),
                new EfOrderPaymentAuthorisationRepository(dbContext),
                new EfOrderingOutboxStore(dbContext),
                _timeProvider);

        try
        {
            await handler.HandleAsync(
                cancelled,
                message.MessageId,
                cancellationToken);
        }
        catch (OrderCancellationException exception)
        {
            throw new NonRetryableIntegrationMessageException(
                exception.Message);
        }
    }
}
