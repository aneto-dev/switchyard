using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Switchyard.IntegrationContracts.Fulfilment;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.Inventory.Application.Reservations;
using Switchyard.Inventory.Infrastructure.Persistence;
using Switchyard.Messaging;
using Switchyard.Worker;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class InventoryShipmentDispatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DispatchedStockLeavesOnHandAndReservedStockOnce()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var postgres = await StartPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await MigrateAndSeedAsync(connectionString, cancellationToken);

        var orderId = Guid.NewGuid();
        var pump = await ReserveAsync(connectionString, orderId, "PUMP", 2, cancellationToken);
        await ReserveAsync(connectionString, orderId, "LIGHT", 1, cancellationToken);

        // Only the pump is committed: the light's commit is still in flight when the shipment leaves.
        await using (var dbContext = CreateDbContext(connectionString))
        {
            await new EfInventoryReservationLifecycleStore(dbContext)
                .CommitAsync(pump.RequestId, orderId, pump.ReservationId, Now.AddMinutes(1), cancellationToken);
        }

        var consumer = CreateConsumer(connectionString);
        var shipmentId = Guid.NewGuid();
        var dispatched = Envelope(orderId, shipmentId, ("PUMP", 1), ("LIGHT", 1));

        await consumer.ConsumeAsync(dispatched, cancellationToken);
        await consumer.ConsumeAsync(dispatched, cancellationToken);

        // The same shipment reported again in a new message is recognised and changes nothing.
        await consumer.ConsumeAsync(Envelope(orderId, shipmentId, ("PUMP", 1), ("LIGHT", 1)), cancellationToken);

        Assert.Equal((4, 1), await ReadStockAsync(connectionString, "PUMP", cancellationToken));
        Assert.Equal((2, 0), await ReadStockAsync(connectionString, "LIGHT", cancellationToken));
        Assert.Equal(2L, await ScalarAsync<long>(connectionString, "SELECT count(*) FROM inventory.stock_dispatches", cancellationToken));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                connectionString,
                $"SELECT count(*) FROM inventory.reservation_requests WHERE order_id = '{orderId:D}' AND committed_at_utc IS NOT NULL",
                cancellationToken));

        // More than Inventory holds, or the same shipment with different lines, needs an operator.
        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () => consumer.ConsumeAsync(Envelope(orderId, Guid.NewGuid(), ("PUMP", 2)), cancellationToken));
        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () => consumer.ConsumeAsync(Envelope(orderId, shipmentId, ("PUMP", 2)), cancellationToken));
        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () => consumer.ConsumeAsync(Envelope(orderId, Guid.NewGuid(), (null, 1)), cancellationToken));

        Assert.Equal((4, 1), await ReadStockAsync(connectionString, "PUMP", cancellationToken));

        // Releasing the part-shipped reservation returns only the unit still held.
        await consumer.ConsumeAsync(ReleaseEnvelope(orderId, pump), cancellationToken);

        Assert.Equal((4, 0), await ReadStockAsync(connectionString, "PUMP", cancellationToken));
    }

    private static IntegrationMessageEnvelope Envelope(Guid orderId, Guid shipmentId, params (string? Sku, int Quantity)[] lines) =>
        new(
            Guid.NewGuid(),
            ShipmentDispatchedV1.MessageType,
            JsonSerializer.Serialize(
                new ShipmentDispatchedV1(
                    orderId,
                    shipmentId,
                    "SW-00100300",
                    lines.Select(line => new ShipmentLineV1(Guid.NewGuid(), line.Quantity, line.Sku)).ToArray(),
                    Now.AddHours(1)),
                JsonSerializerOptions.Web),
            Now.AddHours(1),
            orderId,
            Guid.NewGuid());

    private static IntegrationMessageEnvelope ReleaseEnvelope(Guid orderId, Reservation reservation) =>
        new(
            Guid.NewGuid(),
            ReleaseInventoryReservationV1.MessageType,
            JsonSerializer.Serialize(
                new ReleaseInventoryReservationV1(
                    reservation.RequestId, orderId, reservation.ReservationId, ReleaseInventoryReservationV1.CompensationReason),
                JsonSerializerOptions.Web),
            Now.AddHours(2),
            orderId,
            Guid.NewGuid());

    private static InventoryInboundMessageConsumer CreateConsumer(string connectionString)
    {
        var timeProvider = new FixedTimeProvider(Now.AddHours(2));

        return new InventoryInboundMessageConsumer(
            new TestInventoryDbContextFactory(connectionString),
            timeProvider,
            new IInventoryInboundMessageRoute[]
            {
                new ShipmentDispatchedInventoryInboundMessageRoute(),
                new ReleaseInventoryInboundMessageRoute(timeProvider)
            });
    }

    private static async Task<Reservation> ReserveAsync(
        string connectionString, Guid orderId, string skuCode, int quantity, CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid();
        await using var dbContext = CreateDbContext(connectionString);
        var result = await new ReserveInventoryHandler(
                new EfInventoryReservationStore(dbContext),
                new InventoryReservationPolicy(TimeSpan.FromMinutes(15)),
                new FixedTimeProvider(Now))
            .HandleAsync(new ReserveInventoryCommand(requestId, orderId, skuCode, quantity), cancellationToken);

        Assert.Equal(InventoryReservationOutcome.Reserved, result.Outcome);

        return new Reservation(requestId, result.ReservationId!.Value);
    }

    private static async Task MigrateAndSeedAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using (var dbContext = CreateDbContext(connectionString))
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO inventory.stock_items VALUES ('PUMP', 5, 0), ('LIGHT', 3, 0);", connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<(int OnHand, int Reserved)> ReadStockAsync(
        string connectionString, string skuCode, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT on_hand_quantity, reserved_quantity FROM inventory.stock_items WHERE sku_code = @sku;", connection);
        command.Parameters.AddWithValue("sku", skuCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));

        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);

        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static InventoryDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(connectionString).Options);

    private static async Task<PostgreSqlContainer> StartPostgresAsync(CancellationToken cancellationToken)
    {
        var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_inventory_dispatch_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();
        await postgres.StartAsync(cancellationToken);
        return postgres;
    }

    private sealed record Reservation(Guid RequestId, Guid ReservationId);

    private sealed class TestInventoryDbContextFactory(string connectionString) : IDbContextFactory<InventoryDbContext>
    {
        public InventoryDbContext CreateDbContext() => InventoryShipmentDispatchTests.CreateDbContext(connectionString);

        public Task<InventoryDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
