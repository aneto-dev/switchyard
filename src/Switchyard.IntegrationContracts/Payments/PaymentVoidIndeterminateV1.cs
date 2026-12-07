namespace Switchyard.IntegrationContracts.Payments;

public sealed record PaymentVoidIndeterminateV1(
    Guid RequestId,
    Guid OrderId,
    Guid PaymentId,
    string? ProviderReference,
    DateTimeOffset ObservedAtUtc)
{
    public const string MessageType =
        "payments.event.void-indeterminate.v1";
}
