using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Messaging;
using Switchyard.Payments.Application.Authorisation;
using Switchyard.Payments.Application.Settlement;
using Switchyard.Payments.Domain.Payments;
using Switchyard.Payments.Domain.Settlement;
using Switchyard.Payments.Infrastructure.Persistence;
using Switchyard.Payments.Infrastructure.ProviderSimulation;
using Switchyard.Worker;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class PaymentCaptureInboundMessageTests
{
    [Fact]
    public async Task CaptureCommandUsesExistingSettlementIdempotencyAcrossReplay()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            new PostgreSqlBuilder("postgres:18-alpine")
                .WithDatabase("switchyard_capture_inbound_test")
                .WithUsername("switchyard")
                .WithPassword("switchyard-test-only")
                .Build();

        await postgres.StartAsync(cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await using (var migrations = CreateDbContext(connectionString))
        {
            await migrations.Database.MigrateAsync(cancellationToken);
        }

        var now =
            new DateTimeOffset(
                2026,
                11,
                3,
                12,
                10,
                0,
                TimeSpan.Zero);

        var provider =
            new SimulatedPaymentAuthorisationProvider(
                SimulatedPaymentAuthorisationScenario.Authorise);

        var authorisationRequestId =
            Guid.NewGuid();

        var orderId =
            Guid.NewGuid();

        Guid paymentId;

        await using (var dbContext = CreateDbContext(connectionString))
        {
            var result =
                await new AuthorisePaymentHandler(
                    new EfPaymentAuthorisationStore(dbContext),
                    provider,
                    new FixedTimeProvider(now)).HandleAsync(
                    new AuthorisePaymentCommand(
                        authorisationRequestId,
                        orderId,
                        1299.99m,
                        "GBP"),
                    cancellationToken);

            paymentId = result.PaymentId;
        }

        var captureRequestId =
            Guid.NewGuid();

        var command =
            new CapturePaymentV1(
                captureRequestId,
                orderId,
                paymentId);

        var envelope =
            new IntegrationMessageEnvelope(
                Guid.NewGuid(),
                CapturePaymentV1.MessageType,
                JsonSerializer.Serialize(
                    command,
                    JsonSerializerOptions.Web),
                now.AddMinutes(1),
                orderId,
                Guid.NewGuid());

        var consumer =
            new PaymentsInboundMessageConsumer(
                new TestPaymentsDbContextFactory(
                    connectionString),
                provider,
                provider,
                new FixedTimeProvider(
                    now.AddMinutes(1)));

        await consumer.ConsumeAsync(
            envelope,
            cancellationToken);

        await consumer.ConsumeAsync(
            envelope,
            cancellationToken);

        Assert.Equal(
            1,
            provider.SettlementInvocationCount);

        await using var connection =
            new Npgsql.NpgsqlConnection(
                connectionString);

        await connection.OpenAsync(
            cancellationToken);

        await using var sql =
            new Npgsql.NpgsqlCommand(
                """
                SELECT action, status
                FROM payments.settlement_attempts
                WHERE request_id = @request_id;
                """,
                connection);

        sql.Parameters.AddWithValue(
            "request_id",
            captureRequestId);

        await using var reader =
            await sql.ExecuteReaderAsync(
                cancellationToken);

        Assert.True(
            await reader.ReadAsync(
                cancellationToken));

        Assert.Equal(
            (int)PaymentSettlementAction.Capture,
            reader.GetInt32(0));

        Assert.Equal(
            (int)PaymentSettlementStatus.Succeeded,
            reader.GetInt32(1));

        await reader.DisposeAsync();

        await using var outcomeSql =
            new Npgsql.NpgsqlCommand(
                """
                SELECT message_type, payload::text
                FROM payments.outbox_messages
                WHERE correlation_id = @order_id
                  AND message_type = @message_type;
                """,
                connection);

        outcomeSql.Parameters.AddWithValue(
            "order_id",
            orderId);

        outcomeSql.Parameters.AddWithValue(
            "message_type",
            PaymentCapturedV1.MessageType);

        await using var outcomeReader =
            await outcomeSql.ExecuteReaderAsync(
                cancellationToken);

        Assert.True(
            await outcomeReader.ReadAsync(
                cancellationToken));

        Assert.Equal(
            PaymentCapturedV1.MessageType,
            outcomeReader.GetString(0));

        var captured =
            JsonSerializer.Deserialize<PaymentCapturedV1>(
                outcomeReader.GetString(1),
                JsonSerializerOptions.Web);

        Assert.NotNull(captured);
        Assert.Equal(captureRequestId, captured.RequestId);
        Assert.Equal(orderId, captured.OrderId);
        Assert.Equal(paymentId, captured.PaymentId);

        Assert.False(
            await outcomeReader.ReadAsync(
                cancellationToken));
    }

    [Fact]
    public async Task VoidCommandVoidsAuthorisationOnceAndBlocksLaterCapture()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_void_inbound_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        await using (var migrations = CreateDbContext(connectionString))
        {
            await migrations.Database.MigrateAsync(cancellationToken);
        }

        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var provider = new SimulatedPaymentAuthorisationProvider(SimulatedPaymentAuthorisationScenario.Authorise);
        var orderId = Guid.NewGuid();
        Guid paymentId;

        await using (var dbContext = CreateDbContext(connectionString))
        {
            var result = await new AuthorisePaymentHandler(
                    new EfPaymentAuthorisationStore(dbContext), provider, new FixedTimeProvider(now))
                .HandleAsync(new AuthorisePaymentCommand(Guid.NewGuid(), orderId, 49.99m, "GBP"), cancellationToken);

            paymentId = result.PaymentId;
        }

        var consumer = new PaymentsInboundMessageConsumer(
            new TestPaymentsDbContextFactory(connectionString), provider, provider, new FixedTimeProvider(now.AddMinutes(1)));

        var voidRequestId = Guid.NewGuid();
        var voidEnvelope = new IntegrationMessageEnvelope(
            Guid.NewGuid(),
            VoidPaymentV1.MessageType,
            JsonSerializer.Serialize(new VoidPaymentV1(voidRequestId, orderId, paymentId), JsonSerializerOptions.Web),
            now.AddMinutes(1),
            orderId,
            Guid.NewGuid());

        await consumer.ConsumeAsync(voidEnvelope, cancellationToken);
        await consumer.ConsumeAsync(voidEnvelope, cancellationToken);

        Assert.Equal(1, provider.SettlementInvocationCount);

        // One settlement per payment: a capture that arrives after the void is refused, not retried.
        var captureEnvelope = new IntegrationMessageEnvelope(
            Guid.NewGuid(),
            CapturePaymentV1.MessageType,
            JsonSerializer.Serialize(new CapturePaymentV1(Guid.NewGuid(), orderId, paymentId), JsonSerializerOptions.Web),
            now.AddMinutes(2),
            orderId,
            Guid.NewGuid());

        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () => consumer.ConsumeAsync(captureEnvelope, cancellationToken));

        Assert.Equal(1, provider.SettlementInvocationCount);

        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using (var sql = new Npgsql.NpgsqlCommand(
                         "SELECT action, status FROM payments.settlement_attempts WHERE payment_id = @payment_id;",
                         connection))
        {
            sql.Parameters.AddWithValue("payment_id", paymentId);
            await using var reader = await sql.ExecuteReaderAsync(cancellationToken);

            Assert.True(await reader.ReadAsync(cancellationToken));
            Assert.Equal((int)PaymentSettlementAction.Void, reader.GetInt32(0));
            Assert.Equal((int)PaymentSettlementStatus.Succeeded, reader.GetInt32(1));
            Assert.False(await reader.ReadAsync(cancellationToken));
        }

        await using var outcomeSql = new Npgsql.NpgsqlCommand(
            """
            SELECT message_type, payload::text
            FROM payments.outbox_messages
            WHERE correlation_id = @order_id;
            """,
            connection);

        outcomeSql.Parameters.AddWithValue("order_id", orderId);
        await using var outcomeReader = await outcomeSql.ExecuteReaderAsync(cancellationToken);

        var outcomes = new List<(string MessageType, string Payload)>();

        while (await outcomeReader.ReadAsync(cancellationToken))
        {
            outcomes.Add((outcomeReader.GetString(0), outcomeReader.GetString(1)));
        }

        var voided = Assert.Single(outcomes, outcome => outcome.MessageType == PaymentVoidedV1.MessageType);
        Assert.DoesNotContain(outcomes, outcome => outcome.MessageType == PaymentCapturedV1.MessageType);

        var payload = JsonSerializer.Deserialize<PaymentVoidedV1>(voided.Payload, JsonSerializerOptions.Web);
        Assert.NotNull(payload);
        Assert.Equal(voidRequestId, payload.RequestId);
        Assert.Equal(paymentId, payload.PaymentId);
        Assert.False(string.IsNullOrWhiteSpace(payload.ProviderReference));
    }

    private static PaymentsDbContext CreateDbContext(
        string connectionString)
    {
        var options =
            new DbContextOptionsBuilder<PaymentsDbContext>()
                .UseNpgsql(connectionString)
                .Options;

        return new PaymentsDbContext(options);
    }

    private sealed class TestPaymentsDbContextFactory :
        IDbContextFactory<PaymentsDbContext>
    {
        private readonly string _connectionString;

        public TestPaymentsDbContextFactory(
            string connectionString)
        {
            _connectionString = connectionString;
        }

        public PaymentsDbContext CreateDbContext() =>
            PaymentCaptureInboundMessageTests.CreateDbContext(
                _connectionString);

        public Task<PaymentsDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
