namespace Switchyard.Inventory.Infrastructure.Persistence;

// One row per SKU per dispatched shipment: the stock movement out of the warehouse.
internal sealed class StockDispatchRecord
{
    public Guid ShipmentId { get; set; }
    public string SkuCode { get; set; } = string.Empty;
    public Guid OrderId { get; set; }
    public int Quantity { get; set; }
    public DateTimeOffset DispatchedAtUtc { get; set; }
}
