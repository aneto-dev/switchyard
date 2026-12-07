using System.Text.Json;
using Switchyard.IntegrationContracts.Fulfilment;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Messaging;
using Switchyard.Ordering.Application.Ports;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Ordering.Application.Placement;

// Fulfilment has already accepted the cancellation, so nothing was prepared or shipped and no money
// was captured. Ordering marks the order cancelled, returns every reservation to stock and asks
// Payments to void the authorisation, all in one transaction with the inbox record.
public sealed class OrderCancellationHandler
{
    private readonly IOrderRepository _orderRepository;
    private readonly IOrderPlacementProcessRepository _processRepository;
    private readonly IOrderPaymentAuthorisationRepository _authorisationRepository;
    private readonly IOutboxWriter _outboxWriter;
    private readonly TimeProvider _timeProvider;

    public OrderCancellationHandler(
        IOrderRepository orderRepository,
        IOrderPlacementProcessRepository processRepository,
        IOrderPaymentAuthorisationRepository authorisationRepository,
        IOutboxWriter outboxWriter,
        TimeProvider timeProvider)
    {
        _orderRepository = orderRepository ?? throw new ArgumentNullException(nameof(orderRepository));
        _processRepository = processRepository ?? throw new ArgumentNullException(nameof(processRepository));
        _authorisationRepository =
            authorisationRepository ?? throw new ArgumentNullException(nameof(authorisationRepository));
        _outboxWriter = outboxWriter ?? throw new ArgumentNullException(nameof(outboxWriter));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task HandleAsync(
        OrderFulfilmentCancelledV1 cancelled,
        Guid causationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cancelled);

        if (causationId == Guid.Empty)
        {
            throw new ArgumentException("Causation ID cannot be empty.", nameof(causationId));
        }

        var orderId = new OrderId(cancelled.OrderId);

        // The process row lock serialises this with every other outcome for the order.
        var process =
            await _processRepository.GetByOrderIdForUpdateAsync(orderId, cancellationToken) ??
            throw new OrderCancellationException($"Order-placement process '{cancelled.OrderId}' does not exist.");

        var order =
            await _orderRepository.GetByIdAsync(orderId, cancellationToken) ??
            throw new OrderCancellationException($"Order '{cancelled.OrderId}' does not exist.");

        if (order.Status == OrderStatus.Cancelled)
        {
            return;
        }

        if (order.Status != OrderStatus.Confirmed)
        {
            throw new OrderCancellationException(
                $"Order '{cancelled.OrderId}' cannot be cancelled from status '{order.Status}'.");
        }

        var authorisation =
            await _authorisationRepository.GetByOrderIdAsync(orderId, cancellationToken);

        if (authorisation is not { Outcome: PaymentAuthorisationOutcome.Authorised, PaymentId: { } paymentId })
        {
            throw new OrderCancellationException(
                $"Confirmed order '{cancelled.OrderId}' has no authorised payment to void.");
        }

        var now = _timeProvider.GetUtcNow();
        var releases = process.BeginCancellation(now);

        order.Cancel();

        await _orderRepository.UpdateAsync(order, cancellationToken);
        await _processRepository.UpdateAsync(process, cancellationToken);

        foreach (var release in releases)
        {
            await AddAsync(
                ReleaseInventoryReservationV1.MessageType,
                new ReleaseInventoryReservationV1(
                    release.ReservationRequestId,
                    cancelled.OrderId,
                    release.ReservationId,
                    ReleaseInventoryReservationV1.CancellationReason),
                cancelled.OrderId,
                causationId,
                now,
                cancellationToken);
        }

        // The cancellation ID doubles as the void's request ID, so a redelivered event cannot void twice.
        await AddAsync(
            VoidPaymentV1.MessageType,
            new VoidPaymentV1(cancelled.CancellationId, cancelled.OrderId, paymentId),
            cancelled.OrderId,
            causationId,
            now,
            cancellationToken);
    }

    private Task AddAsync<T>(
        string messageType,
        T payload,
        Guid orderId,
        Guid causationId,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken) =>
        _outboxWriter.AddAsync(
            new IntegrationMessageEnvelope(
                Guid.NewGuid(),
                messageType,
                JsonSerializer.Serialize(payload, JsonSerializerOptions.Web),
                occurredAtUtc,
                orderId,
                causationId),
            cancellationToken);
}
