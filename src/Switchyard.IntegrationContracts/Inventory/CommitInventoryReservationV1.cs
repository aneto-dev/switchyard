namespace Switchyard.IntegrationContracts.Inventory;

// Sent by Ordering when an order is confirmed, so the reservation stops being a temporary hold
// that expiry could return to stock.
public sealed record CommitInventoryReservationV1(
    Guid RequestId,
    Guid OrderId,
    Guid ReservationId)
{
    public const string MessageType = "inventory.command.commit.v1";
}
