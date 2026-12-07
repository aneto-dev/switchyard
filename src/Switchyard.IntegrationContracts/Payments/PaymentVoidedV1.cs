namespace Switchyard.IntegrationContracts.Payments;

public sealed record PaymentVoidedV1(
    Guid RequestId,
    Guid OrderId,
    Guid PaymentId,
    string ProviderReference,
    DateTimeOffset VoidedAtUtc)
{
    public const string MessageType =
        "payments.event.voided.v1";
}
