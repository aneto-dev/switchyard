namespace Switchyard.IntegrationContracts.Fulfilment;

// SkuCode was added after v1 shipped, so messages written before it arrived carry null.
public sealed record ShipmentLineV1(
    Guid OrderLineId,
    int Quantity,
    string? SkuCode = null);
