using System.Text.Json;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.IntegrationContracts.Ordering;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Messaging;
using Switchyard.Ordering.Application.Ports;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Ordering.Application.Placement;

public sealed class OrderingPaymentOutcomeHandler
{
    private const int MaxPaymentTextLength = 100;

    private readonly IOrderRepository _orderRepository;
    private readonly IOrderPlacementProcessRepository _processRepository;
    private readonly IOrderPaymentAuthorisationRepository _authorisationRepository;
    private readonly IOutboxWriter _outboxWriter;
    private readonly TimeProvider _timeProvider;

    public OrderingPaymentOutcomeHandler(
        IOrderRepository orderRepository,
        IOrderPlacementProcessRepository processRepository,
        IOrderPaymentAuthorisationRepository authorisationRepository,
        IOutboxWriter outboxWriter,
        TimeProvider timeProvider)
    {
        _orderRepository =
            orderRepository ??
            throw new ArgumentNullException(nameof(orderRepository));

        _processRepository =
            processRepository ??
            throw new ArgumentNullException(nameof(processRepository));

        _authorisationRepository =
            authorisationRepository ??
            throw new ArgumentNullException(nameof(authorisationRepository));

        _outboxWriter =
            outboxWriter ??
            throw new ArgumentNullException(nameof(outboxWriter));

        _timeProvider =
            timeProvider ??
            throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task HandleAuthorisedAsync(
        PaymentAuthorisedV1 outcome,
        Guid causationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(
            outcome);
        EnsureCausationId(
            causationId);

        var process =
            await LoadProcessForUpdateAsync(
                outcome.OrderId,
                cancellationToken);

        var order =
            await LoadOrderAsync(
                process.OrderId,
                cancellationToken);

        EnsureAmountMatches(
            order,
            outcome.Amount,
            outcome.Currency);

        var handledAtUtc =
            _timeProvider.GetUtcNow();

        var transition =
            process.RecordPaymentAuthorised(
                outcome.RequestId,
                handledAtUtc);

        // Record what Payments reported even when the placement cannot advance on it, such
        // as an authorisation that arrives after the reservation deadline.
        await RecordAuthorisationAsync(
            process,
            new PaymentAuthorisationObservation(
                outcome.RequestId,
                outcome.PaymentId,
                PaymentAuthorisationOutcome.Authorised,
                outcome.Amount,
                outcome.Currency,
                outcome.ProviderReference,
                Reason: null,
                ReconciliationAttemptCount: null,
                outcome.AuthorisedAtUtc),
            cancellationToken);

        if (!transition.Changed)
        {
            EnsureOrderMatchesProcess(
                process,
                order);

            return;
        }

        if (transition.ConfirmOrder)
        {
            if (process.State !=
                OrderPlacementState.Confirming)
            {
                throw new OrderPlacementPaymentOutcomeException(
                    $"Payment-authorised confirmation requires process state '{OrderPlacementState.Confirming}', not '{process.State}'.");
            }

            if (order.Status != OrderStatus.Pending)
            {
                throw new OrderPlacementPaymentOutcomeException(
                    $"Order '{order.Id.Value}' cannot confirm from status '{order.Status}'.");
            }

            order.Confirm();

            process.CompleteConfirmation(
                handledAtUtc);

            await _processRepository.UpdateAsync(
                process,
                cancellationToken);

            await _orderRepository.UpdateAsync(
                order,
                cancellationToken);

            await StageOrderConfirmedAsync(
                order,
                outcome.PaymentId,
                causationId,
                handledAtUtc,
                cancellationToken);

            await StageReservationCommitsAsync(
                process,
                causationId,
                handledAtUtc,
                cancellationToken);

            return;
        }

        await _processRepository.UpdateAsync(
            process,
            cancellationToken);

        if (process.State ==
            OrderPlacementState.NeedsAttention)
        {
            if (order.Status != OrderStatus.Pending)
            {
                throw new OrderPlacementPaymentOutcomeException(
                    $"NeedsAttention placement '{process.OrderId.Value}' has order status '{order.Status}'.");
            }

            return;
        }

        throw new OrderPlacementPaymentOutcomeException(
            "Payment-authorised transition produced an unsupported Ordering state.");
    }

    public async Task HandleFailedAsync(
        PaymentAuthorisationFailedV1 outcome,
        Guid causationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(
            outcome);
        EnsureCausationId(
            causationId);

        var process =
            await LoadProcessForUpdateAsync(
                outcome.OrderId,
                cancellationToken);

        var order =
            await LoadOrderAsync(
                process.OrderId,
                cancellationToken);

        EnsureAmountMatches(
            order,
            outcome.Amount,
            outcome.Currency);

        var handledAtUtc =
            _timeProvider.GetUtcNow();

        var transition =
            process.RecordPaymentFailed(
                outcome.RequestId,
                handledAtUtc);

        await RecordAuthorisationAsync(
            process,
            new PaymentAuthorisationObservation(
                outcome.RequestId,
                outcome.PaymentId,
                PaymentAuthorisationOutcome.Failed,
                outcome.Amount,
                outcome.Currency,
                outcome.ProviderReference,
                outcome.Reason,
                ReconciliationAttemptCount: null,
                outcome.FailedAtUtc),
            cancellationToken);

        if (!transition.Changed)
        {
            EnsureOrderMatchesProcess(
                process,
                order);

            return;
        }

        if (order.Status != OrderStatus.Pending)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Order '{order.Id.Value}' cannot enter payment compensation from status '{order.Status}'.");
        }

        await _processRepository.UpdateAsync(
            process,
            cancellationToken);

        await StageReleasesAsync(
            process,
            transition.Releases,
            causationId,
            handledAtUtc,
            cancellationToken);

        if (transition.FailOrder)
        {
            order.Fail();

            await _orderRepository.UpdateAsync(
                order,
                cancellationToken);
        }
    }

    public async Task HandleIndeterminateAsync(
        PaymentAuthorisationIndeterminateV1 outcome,
        Guid causationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(
            outcome);
        EnsureCausationId(
            causationId);

        var process =
            await LoadProcessForUpdateAsync(
                outcome.OrderId,
                cancellationToken);

        var order =
            await LoadOrderAsync(
                process.OrderId,
                cancellationToken);

        EnsureAmountMatches(
            order,
            outcome.Amount,
            outcome.Currency);

        var transition =
            process.RecordPaymentIndeterminate(
                outcome.RequestId,
                _timeProvider.GetUtcNow());

        await RecordAuthorisationAsync(
            process,
            new PaymentAuthorisationObservation(
                outcome.RequestId,
                outcome.PaymentId,
                PaymentAuthorisationOutcome.Indeterminate,
                outcome.Amount,
                outcome.Currency,
                outcome.ProviderReference,
                Reason: null,
                ReconciliationAttemptCount: null,
                outcome.IndeterminateAtUtc),
            cancellationToken);

        if (!transition.Changed)
        {
            EnsureOrderMatchesProcess(
                process,
                order);

            return;
        }

        if (order.Status != OrderStatus.Pending)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Order '{order.Id.Value}' cannot become payment-indeterminate from status '{order.Status}'.");
        }

        await _processRepository.UpdateAsync(
            process,
            cancellationToken);
    }

    public async Task HandleNeedsAttentionAsync(
        PaymentAuthorisationNeedsAttentionV1 outcome,
        Guid causationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(
            outcome);
        EnsureCausationId(
            causationId);

        var process =
            await LoadProcessForUpdateAsync(
                outcome.OrderId,
                cancellationToken);

        var order =
            await LoadOrderAsync(
                process.OrderId,
                cancellationToken);

        EnsureAmountMatches(
            order,
            outcome.Amount,
            outcome.Currency);

        var transition =
            process.RecordPaymentNeedsAttention(
                outcome.RequestId,
                _timeProvider.GetUtcNow());

        await RecordAuthorisationAsync(
            process,
            new PaymentAuthorisationObservation(
                outcome.RequestId,
                outcome.PaymentId,
                PaymentAuthorisationOutcome.NeedsAttention,
                outcome.Amount,
                outcome.Currency,
                outcome.ProviderReference,
                outcome.Reason,
                outcome.ReconciliationAttemptCount,
                outcome.ObservedAtUtc),
            cancellationToken);

        if (!transition.Changed)
        {
            EnsureOrderMatchesProcess(
                process,
                order);

            return;
        }

        if (order.Status != OrderStatus.Pending)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Order '{order.Id.Value}' cannot enter NeedsAttention from status '{order.Status}'.");
        }

        await _processRepository.UpdateAsync(
            process,
            cancellationToken);
    }

    private async Task StageOrderConfirmedAsync(
        Order order,
        Guid paymentId,
        Guid causationId,
        DateTimeOffset confirmedAtUtc,
        CancellationToken cancellationToken)
    {
        var integrationEvent =
            new OrderConfirmedV1(
                order.Id.Value,
                paymentId,
                order.OrderNumber.Value,
                order.Total.Amount,
                order.Total.Currency,
                confirmedAtUtc,
                order.Lines
                     .Select(
                         line =>
                             new OrderConfirmedLineV1(
                                 line.Id.Value,
                                 line.Product.SkuCode.Value,
                                 line.Product.ProductName,
                                 line.Quantity))
                     .ToArray());

        await _outboxWriter.AddAsync(
            new IntegrationMessageEnvelope(
                Guid.NewGuid(),
                OrderConfirmedV1.MessageType,
                JsonSerializer.Serialize(
                    integrationEvent,
                    JsonSerializerOptions.Web),
                confirmedAtUtc,
                order.Id.Value,
                causationId),
            cancellationToken);

        var commercialSnapshot =
            new OrderCommercialSnapshotV1(
                order.Id.Value,
                paymentId,
                order.OrderNumber.Value,
                order.Total.Amount,
                order.Total.Currency,
                confirmedAtUtc,
                order.Lines
                     .Select(
                         line =>
                             new OrderCommercialSnapshotLineV1(
                                 line.Id.Value,
                                 line.Quantity,
                                 line.UnitPrice.Amount,
                                 line.UnitPrice.Currency))
                     .ToArray());

        await _outboxWriter.AddAsync(
            new IntegrationMessageEnvelope(
                Guid.NewGuid(),
                OrderCommercialSnapshotV1.MessageType,
                JsonSerializer.Serialize(
                    commercialSnapshot,
                    JsonSerializerOptions.Web),
                confirmedAtUtc,
                order.Id.Value,
                causationId),
            cancellationToken);
    }

    // Confirmation turns every reservation into stock held for this order, so Inventory must stop
    // treating it as a temporary hold. Written in the same transaction as the confirmation.
    private async Task StageReservationCommitsAsync(
        OrderPlacementProcess process,
        Guid causationId,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken)
    {
        foreach (var line in process.Lines)
        {
            if (line.State != OrderPlacementLineState.Reserved || line.ReservationId is not { } reservationId)
            {
                throw new OrderPlacementPaymentOutcomeException(
                    $"Confirmed placement '{process.OrderId.Value}' has line '{line.OrderLineId.Value}' " +
                    $"in state '{line.State}' instead of a live reservation.");
            }

            await _outboxWriter.AddAsync(
                new IntegrationMessageEnvelope(
                    Guid.NewGuid(),
                    CommitInventoryReservationV1.MessageType,
                    JsonSerializer.Serialize(
                        new CommitInventoryReservationV1(
                            line.ReservationRequestId,
                            process.OrderId.Value,
                            reservationId),
                        JsonSerializerOptions.Web),
                    occurredAtUtc,
                    process.OrderId.Value,
                    causationId),
                cancellationToken);
        }
    }

    private async Task StageReleasesAsync(
        OrderPlacementProcess process,
        IReadOnlyList<OrderPlacementRelease> releases,
        Guid causationId,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken)
    {
        foreach (var release in releases)
        {
            var command =
                new ReleaseInventoryReservationV1(
                    release.ReservationRequestId,
                    process.OrderId.Value,
                    release.ReservationId,
                    ReleaseInventoryReservationV1.CompensationReason);

            await _outboxWriter.AddAsync(
                new IntegrationMessageEnvelope(
                    Guid.NewGuid(),
                    ReleaseInventoryReservationV1.MessageType,
                    JsonSerializer.Serialize(
                        command,
                        JsonSerializerOptions.Web),
                    occurredAtUtc,
                    process.OrderId.Value,
                    causationId),
                cancellationToken);
        }
    }

    private async Task RecordAuthorisationAsync(
        OrderPlacementProcess process,
        PaymentAuthorisationObservation observation,
        CancellationToken cancellationToken)
    {
        EnsureFitsColumn(observation.ProviderReference, "provider reference");
        EnsureFitsColumn(observation.Reason, "reason");

        var recordedAtUtc =
            _timeProvider.GetUtcNow();

        var existing =
            await _authorisationRepository.GetByOrderIdAsync(
                process.OrderId,
                cancellationToken);

        if (existing is null)
        {
            await _authorisationRepository.AddAsync(
                OrderPaymentAuthorisation.Start(
                    process.OrderId,
                    observation,
                    recordedAtUtc),
                cancellationToken);

            return;
        }

        if (existing.Apply(
                observation,
                recordedAtUtc))
        {
            await _authorisationRepository.UpdateAsync(
                existing,
                cancellationToken);
        }
    }

    private static void EnsureFitsColumn(
        string? value,
        string name)
    {
        if (value is { Length: > MaxPaymentTextLength })
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment outcome {name} cannot exceed {MaxPaymentTextLength} characters.");
        }
    }

    private async Task<OrderPlacementProcess> LoadProcessForUpdateAsync(
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var process =
            await _processRepository.GetByOrderIdForUpdateAsync(
                new OrderId(orderId),
                cancellationToken);

        return process ??
               throw new OrderPlacementPaymentOutcomeException(
                   $"Order-placement process '{orderId}' does not exist.");
    }

    private async Task<Order> LoadOrderAsync(
        OrderId orderId,
        CancellationToken cancellationToken)
    {
        var order =
            await _orderRepository.GetByIdAsync(
                orderId,
                cancellationToken);

        return order ??
               throw new OrderPlacementPaymentOutcomeException(
                   $"Order '{orderId.Value}' does not exist.");
    }

    private static void EnsureOrderMatchesProcess(
        OrderPlacementProcess process,
        Order order)
    {
        var expectedStatus =
            process.State switch
            {
                OrderPlacementState.Confirmed =>
                    OrderStatus.Confirmed,
                OrderPlacementState.Failed =>
                    OrderStatus.Failed,
                _ =>
                    OrderStatus.Pending
            };

        if (order.Status != expectedStatus)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Placement '{process.OrderId.Value}' state '{process.State}' conflicts with order status '{order.Status}'.");
        }
    }

    private static void EnsureAmountMatches(
        Order order,
        decimal amount,
        string currency)
    {
        if (order.Total.Amount != amount ||
            !string.Equals(
                order.Total.Currency,
                currency,
                StringComparison.Ordinal))
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment outcome amount does not match order '{order.Id.Value}'.");
        }
    }

    private static void EnsureCausationId(
        Guid causationId)
    {
        if (causationId == Guid.Empty)
        {
            throw new ArgumentException(
                "Causation ID cannot be empty.",
                nameof(causationId));
        }
    }
}
