using System.Text.Json;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Messaging;
using Switchyard.Payments.Domain.Settlement;

namespace Switchyard.Worker;

// Turns a resolved capture or void into the event the rest of the system listens for.
// Returns null while the settlement is still pending.
internal static class PaymentSettlementOutcomeMessageFactory
{
    public static IntegrationMessageEnvelope? Build(
        Guid requestId,
        Guid orderId,
        Guid paymentId,
        PaymentSettlementAction action,
        PaymentSettlementStatus status,
        string? providerReference,
        DateTimeOffset? resolvedAtUtc,
        Guid causationId)
    {
        if (status == PaymentSettlementStatus.Pending)
        {
            return null;
        }

        var resolvedAt =
            resolvedAtUtc ??
            throw new InvalidOperationException(
                "A resolved payment settlement requires a resolved time.");

        if (status == PaymentSettlementStatus.Succeeded &&
            string.IsNullOrWhiteSpace(providerReference))
        {
            throw new InvalidOperationException(
                "A successful payment settlement requires a provider reference.");
        }

        (string MessageType, object Payload) outcome = (action, status) switch
        {
            (PaymentSettlementAction.Capture, PaymentSettlementStatus.Succeeded) =>
                (PaymentCapturedV1.MessageType, (object)new PaymentCapturedV1(requestId, orderId, paymentId, providerReference!, resolvedAt)),
            (PaymentSettlementAction.Capture, PaymentSettlementStatus.Indeterminate) =>
                (PaymentCaptureIndeterminateV1.MessageType, (object)new PaymentCaptureIndeterminateV1(requestId, orderId, paymentId, providerReference, resolvedAt)),
            (PaymentSettlementAction.Capture, PaymentSettlementStatus.NotApplied) =>
                (PaymentCaptureNotAppliedV1.MessageType, (object)new PaymentCaptureNotAppliedV1(requestId, orderId, paymentId, providerReference, resolvedAt)),
            (PaymentSettlementAction.Void, PaymentSettlementStatus.Succeeded) =>
                (PaymentVoidedV1.MessageType, (object)new PaymentVoidedV1(requestId, orderId, paymentId, providerReference!, resolvedAt)),
            (PaymentSettlementAction.Void, PaymentSettlementStatus.Indeterminate) =>
                (PaymentVoidIndeterminateV1.MessageType, (object)new PaymentVoidIndeterminateV1(requestId, orderId, paymentId, providerReference, resolvedAt)),
            (PaymentSettlementAction.Void, PaymentSettlementStatus.NotApplied) =>
                (PaymentVoidNotAppliedV1.MessageType, (object)new PaymentVoidNotAppliedV1(requestId, orderId, paymentId, providerReference, resolvedAt)),
            _ =>
                throw new InvalidOperationException(
                    $"Payment settlement outcome '{action}/{status}' cannot be published.")
        };

        return new IntegrationMessageEnvelope(
            Guid.NewGuid(),
            outcome.MessageType,
            JsonSerializer.Serialize(outcome.Payload, outcome.Payload.GetType(), JsonSerializerOptions.Web),
            resolvedAt,
            orderId,
            causationId);
    }
}
