using System.Text.Json;
using Switchyard.IntegrationContracts.Fulfilment;
using Switchyard.Inventory.Application.Reservations;
using Switchyard.Inventory.Infrastructure.Persistence;
using Switchyard.Messaging;

namespace Switchyard.Worker;

// Inventory takes stock off its books when Fulfilment reports the shipment has left.
public sealed class ShipmentDispatchedInventoryInboundMessageRoute : IInventoryInboundMessageRoute
{
    public string MessageType => ShipmentDispatchedV1.MessageType;

    public async Task HandleAsync(
        InventoryDbContext dbContext, IntegrationMessageEnvelope message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(message);

        ShipmentDispatchedV1 dispatched;

        try
        {
            dispatched = JsonSerializer.Deserialize<ShipmentDispatchedV1>(message.PayloadJson, JsonSerializerOptions.Web)
                         ?? throw new JsonException("Shipment dispatched payload is empty.");
        }
        catch (JsonException exception)
        {
            throw new NonRetryableIntegrationMessageException(
                $"Shipment dispatched payload is invalid: {exception.Message}");
        }

        if (dispatched.OrderId == Guid.Empty || dispatched.ShipmentId == Guid.Empty ||
            dispatched.DispatchedAtUtc == default || message.CorrelationId != dispatched.OrderId)
        {
            throw new NonRetryableIntegrationMessageException(
                "Shipment dispatched envelope does not match its payload identities.");
        }

        // Shipments dispatched before lines carried SKUs cannot be matched to stock automatically.
        if (dispatched.Lines is null || dispatched.Lines.Count == 0 ||
            dispatched.Lines.Any(line => line is null || string.IsNullOrWhiteSpace(line.SkuCode) || line.Quantity <= 0))
        {
            throw new NonRetryableIntegrationMessageException(
                $"Shipment '{dispatched.ShipmentId}' has lines without a SKU or a positive quantity.");
        }

        try
        {
            await new RecordShipmentDispatchHandler(new EfInventoryReservationLifecycleStore(dbContext))
                .HandleAsync(
                    new RecordShipmentDispatchCommand(
                        dispatched.OrderId,
                        dispatched.ShipmentId,
                        dispatched.Lines.Select(line => new DispatchedStockLine(line.SkuCode!, line.Quantity)).ToArray(),
                        dispatched.DispatchedAtUtc),
                    cancellationToken);
        }
        // More left the warehouse than Inventory holds for the order: the contexts disagree and an
        // operator has to reconcile the stock.
        catch (InventoryDispatchMismatchException exception)
        {
            throw new NonRetryableIntegrationMessageException(exception.Message);
        }
    }
}
