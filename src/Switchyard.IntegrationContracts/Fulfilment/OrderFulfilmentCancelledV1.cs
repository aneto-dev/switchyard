namespace Switchyard.IntegrationContracts.Fulfilment;

// Published once Fulfilment has cancelled every unit of an order before any were prepared.
public sealed record OrderFulfilmentCancelledV1(
    Guid OrderId,
    Guid CancellationId,
    DateTimeOffset CancelledAtUtc)
{
    public const string MessageType = "fulfilment.event.order-cancelled.v1";
}
