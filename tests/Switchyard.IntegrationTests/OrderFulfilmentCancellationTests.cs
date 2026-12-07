using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Switchyard.Fulfilment.Application.Cancellations;
using Switchyard.Fulfilment.Application.Requests;
using Switchyard.Fulfilment.Application.Units;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using Switchyard.IntegrationContracts.Fulfilment;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class OrderFulfilmentCancellationTests
{
    private static readonly DateTimeOffset ConfirmedAtUtc = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task UnpreparedOrderIsCancelledOnceAndPublishesOneEvent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var postgres = await StartPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await ApplyMigrationsAsync(connectionString, cancellationToken);

        var orderId = Guid.NewGuid();
        // Listed in the reverse of ID order, so the replay below only matches if line order is ignored.
        var lineIds = new[]
        {
            Guid.Parse("ffffffff-0000-0000-0000-000000000001"),
            Guid.Parse("00000000-0000-0000-0000-000000000002")
        };
        await CreateRequestAsync(connectionString, orderId, lineIds, cancellationToken);

        var cancellationId = Guid.NewGuid();
        var first = await CancelAsync(connectionString, orderId, cancellationId, cancellationToken);
        var replay = await CancelAsync(connectionString, orderId, cancellationId, cancellationToken);

        Assert.Equal(FulfilmentCancellationOutcome.Accepted, first.Outcome);
        Assert.False(first.Replayed);
        Assert.Equal(FulfilmentCancellationOutcome.Accepted, replay.Outcome);
        Assert.True(replay.Replayed);

        await using var dbContext = CreateDbContext(connectionString);
        var request = await new EfFulfilmentRequestRepository(dbContext).GetByOrderIdAsync(orderId, cancellationToken);

        Assert.NotNull(request);
        Assert.Equal(FulfilmentRequestStatus.Cancelled, request.Status);
        Assert.All(request.Lines, line => Assert.Equal(line.Quantity, line.CancelledQuantity));

        var payloadJson = Assert.Single(await ReadCancelledEventsAsync(connectionString, orderId, cancellationToken));
        var payload = JsonSerializer.Deserialize<OrderFulfilmentCancelledV1>(payloadJson, JsonSerializerOptions.Web);
        Assert.NotNull(payload);
        Assert.Equal(orderId, payload.OrderId);
        Assert.Equal(cancellationId, payload.CancellationId);
    }

    [Fact]
    public async Task OrderWithAPreparedUnitIsRejectedWithoutPublishing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var postgres = await StartPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await ApplyMigrationsAsync(connectionString, cancellationToken);

        var orderId = Guid.NewGuid();
        var lineIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        await CreateRequestAsync(connectionString, orderId, lineIds, cancellationToken);
        await PrepareUnitAsync(connectionString, orderId, lineIds[1], cancellationToken);

        var result = await CancelAsync(connectionString, orderId, Guid.NewGuid(), cancellationToken);

        Assert.Equal(FulfilmentCancellationOutcome.Rejected, result.Outcome);
        Assert.Equal(FulfilmentCancellationRejectionReason.QuantityNoLongerCancellable, result.RejectionReason);

        await using var dbContext = CreateDbContext(connectionString);
        var request = await new EfFulfilmentRequestRepository(dbContext).GetByOrderIdAsync(orderId, cancellationToken);

        Assert.NotNull(request);
        Assert.Equal(FulfilmentRequestStatus.PartiallyPrepared, request.Status);
        Assert.All(request.Lines, line => Assert.Equal(0, line.CancelledQuantity));
        Assert.Empty(await ReadCancelledEventsAsync(connectionString, orderId, cancellationToken));
    }

    [Fact]
    public async Task CancelledOrderCannotBePrepared()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var postgres = await StartPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await ApplyMigrationsAsync(connectionString, cancellationToken);

        var orderId = Guid.NewGuid();
        var lineIds = new[] { Guid.NewGuid() };
        await CreateRequestAsync(connectionString, orderId, lineIds, cancellationToken);
        await CancelAsync(connectionString, orderId, Guid.NewGuid(), cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => PrepareUnitAsync(connectionString, orderId, lineIds[0], cancellationToken));
    }

    private static async Task CreateRequestAsync(
        string connectionString, Guid orderId, IReadOnlyList<Guid> lineIds, CancellationToken cancellationToken)
    {
        await using var dbContext = CreateDbContext(connectionString);

        await new CreateFulfilmentHandler(new EfFulfilmentRequestRepository(dbContext)).HandleAsync(
            new CreateFulfilmentCommand(
                orderId,
                Guid.NewGuid(),
                $"SW-{orderId:N}"[..12],
                lineIds.Select((lineId, index) =>
                        new CreateFulfilmentLine(lineId, $"SKU-{index}", $"Product {index}", 2))
                    .ToArray(),
                ConfirmedAtUtc),
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task PrepareUnitAsync(
        string connectionString, Guid orderId, Guid lineId, CancellationToken cancellationToken)
    {
        await using var dbContext = CreateDbContext(connectionString);

        await new CreateFulfilmentUnitHandler(new EfFulfilmentRequestRepository(dbContext)).HandleAsync(
            new CreateFulfilmentUnitCommand(
                orderId, Guid.NewGuid(), [new CreateFulfilmentUnitLine(lineId, 1)], ConfirmedAtUtc.AddMinutes(5)),
            cancellationToken);
    }

    private static async Task<CancelFulfilmentResult> CancelAsync(
        string connectionString, Guid orderId, Guid cancellationId, CancellationToken cancellationToken)
    {
        await using var dbContext = CreateDbContext(connectionString);

        return await new CancelOrderFulfilmentHandler(
                new EfFulfilmentRequestRepository(dbContext),
                new EfFulfilmentOutboxStore(dbContext))
            .HandleAsync(
                new CancelOrderFulfilmentCommand(orderId, cancellationId, ConfirmedAtUtc.AddMinutes(10)),
                cancellationToken);
    }

    // Matched on correlation ID, so a row only counts if it was correlated to the order.
    private static async Task<List<string>> ReadCancelledEventsAsync(
        string connectionString, Guid orderId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var sql = new NpgsqlCommand(
            """
            SELECT payload::text
            FROM fulfilment.outbox_messages
            WHERE message_type = @message_type
              AND correlation_id = @order_id;
            """,
            connection);

        sql.Parameters.AddWithValue("message_type", OrderFulfilmentCancelledV1.MessageType);
        sql.Parameters.AddWithValue("order_id", orderId);

        var payloads = new List<string>();
        await using var reader = await sql.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            payloads.Add(reader.GetString(0));
        }

        return payloads;
    }

    private static async Task<PostgreSqlContainer> StartPostgresAsync(CancellationToken cancellationToken)
    {
        var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_order_fulfilment_cancellation_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);

        return postgres;
    }

    private static FulfilmentDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<FulfilmentDbContext>().UseNpgsql(connectionString).Options);

    private static async Task ApplyMigrationsAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var dbContext = CreateDbContext(connectionString);
        await dbContext.Database.MigrateAsync(cancellationToken);
    }
}
