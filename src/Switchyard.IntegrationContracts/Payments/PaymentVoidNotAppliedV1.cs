namespace Switchyard.IntegrationContracts.Payments;

public sealed record PaymentVoidNotAppliedV1(
    Guid RequestId,
    Guid OrderId,
    Guid PaymentId,
    string? ProviderReference,
    DateTimeOffset ResolvedAtUtc)
{
    public const string MessageType =
        "payments.event.void-not-applied.v1";
}
