namespace Switchyard.IntegrationContracts.Payments;

// Sent by Ordering when a cancelled order's authorisation should be released without capture.
public sealed record VoidPaymentV1(
    Guid RequestId,
    Guid OrderId,
    Guid PaymentId)
{
    public const string MessageType = "payments.command.void.v1";
}
