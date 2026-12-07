using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Switchyard.IntegrationContracts.Fulfilment;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.IntegrationContracts.Ordering;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Messaging;
using Switchyard.Ordering.Application.Orders;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;
using Switchyard.Ordering.Infrastructure.Persistence;
using Switchyard.Worker;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class OrderPlacementPaymentOutcomeTests
{
    [Fact]
    public async Task AuthorisedPaymentConfirmsOrderAndProcessIdempotently()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                10,
                0,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-authorised",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(20));

        var authorisedMessageId =
            Guid.NewGuid();

        var envelope =
            CreateAuthorisedEnvelope(
                setup,
                now.AddSeconds(15),
                authorisedMessageId);

        await consumer.ConsumeAsync(
            envelope,
            cancellationToken);

        await consumer.ConsumeAsync(
            envelope,
            cancellationToken);

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.Confirmed,
            process.State);
        Assert.Equal(
            OrderStatus.Confirmed,
            order.Status);

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Authorised, authorisation.Outcome);
        Assert.Equal(setup.PaymentRequestId, authorisation.RequestId);
        Assert.Equal(setup.PaymentId, authorisation.PaymentId);
        Assert.Equal(setup.Amount, authorisation.Amount);
        Assert.Equal("sim-auth-001", authorisation.ProviderReference);
        Assert.Equal(now.AddSeconds(15), authorisation.OutcomeAtUtc);
        Assert.Equal(now.AddSeconds(20), authorisation.RecordedAtUtc);
        Assert.Empty(
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));

        // Confirmation commits every reservation exactly once, even though the outcome was delivered twice.
        var commits =
            await ReadCommitCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            setup.Reservations
                .Select(reservation => (reservation.Command.RequestId, reservation.ReservationId))
                .OrderBy(identity => identity.RequestId),
            commits
                .Select(commit => (commit.RequestId, commit.ReservationId))
                .OrderBy(identity => identity.RequestId));
        Assert.All(commits, commit => Assert.Equal(setup.OrderId, commit.OrderId));

        var confirmedEvent =
            Assert.Single(
                await ReadOrderConfirmedEventsAsync(
                    connectionString,
                    setup.OrderId,
                    cancellationToken));

        Assert.Equal(
            setup.OrderId,
            confirmedEvent.CorrelationId);
        Assert.Equal(
            authorisedMessageId,
            confirmedEvent.CausationId);
        Assert.Equal(
            now.AddSeconds(20),
            confirmedEvent.OccurredAtUtc);

        var payload =
            JsonSerializer.Deserialize<OrderConfirmedV1>(
                confirmedEvent.PayloadJson,
                JsonSerializerOptions.Web);

        Assert.NotNull(
            payload);
        Assert.Equal(
            order.Id.Value,
            payload.OrderId);
        Assert.Equal(
            order.OrderNumber.Value,
            payload.OrderNumber);
        Assert.Equal(
            order.Total.Amount,
            payload.TotalAmount);
        Assert.Equal(
            order.Total.Currency,
            payload.Currency);
        Assert.Equal(
            now.AddSeconds(20),
            payload.ConfirmedAtUtc);
        Assert.Collection(
            payload.Lines,
            line =>
            {
                Assert.Equal("BIKE-001", line.SkuCode);
                Assert.Equal("Road Bike", line.ProductName);
                Assert.Equal(1, line.Quantity);
            },
            line =>
            {
                Assert.Equal("HELMET-001", line.SkuCode);
                Assert.Equal("Helmet", line.ProductName);
                Assert.Equal(1, line.Quantity);
            });

        var commercialEnvelope =
            Assert.Single(
                await ReadOrderCommercialSnapshotsAsync(
                    connectionString,
                    setup.OrderId,
                    cancellationToken));

        Assert.Equal(
            authorisedMessageId,
            commercialEnvelope.CausationId);

        var commercial =
            JsonSerializer.Deserialize<OrderCommercialSnapshotV1>(
                commercialEnvelope.PayloadJson,
                JsonSerializerOptions.Web);

        Assert.NotNull(commercial);
        Assert.Equal(order.Id.Value, commercial.OrderId);
        Assert.Equal(order.Total.Amount, commercial.TotalAmount);
        Assert.Equal(order.Total.Currency, commercial.Currency);
        Assert.Collection(
            commercial.Lines,
            line =>
            {
                Assert.Equal(1, line.Quantity);
                Assert.Equal(1299.99m, line.UnitPriceAmount);
                Assert.Equal("GBP", line.Currency);
            },
            line =>
            {
                Assert.Equal(1, line.Quantity);
                Assert.Equal(99.99m, line.UnitPriceAmount);
                Assert.Equal("GBP", line.Currency);
            });
    }

    [Fact]
    public async Task DeclinedPaymentStartsInventoryCompensationOnlyOnceAcrossLogicalReplay()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                10,
                10,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-declined",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(20));

        await consumer.ConsumeAsync(
            CreateFailedEnvelope(
                setup,
                PaymentAuthorisationFailedV1.DeclinedReason,
                now.AddSeconds(15)),
            cancellationToken);

        await consumer.ConsumeAsync(
            CreateFailedEnvelope(
                setup,
                PaymentAuthorisationFailedV1.DeclinedReason,
                now.AddSeconds(15),
                Guid.NewGuid()),
            cancellationToken);

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.CompensatingInventory,
            process.State);
        Assert.Equal(
            OrderStatus.Pending,
            order.Status);
        Assert.All(
            process.Lines,
            line =>
                Assert.Equal(
                    OrderPlacementLineState.AwaitingRelease,
                    line.State));

        var releases =
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            setup.Reservations.Count,
            releases.Count);

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Failed, authorisation.Outcome);
        Assert.Equal(setup.PaymentId, authorisation.PaymentId);
        Assert.Equal("sim-decline-001", authorisation.ProviderReference);
        Assert.Equal(PaymentAuthorisationFailedV1.DeclinedReason, authorisation.Reason);

        Assert.Empty(
            await ReadCommitCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));
    }

    [Fact]
    public async Task ReservationValidityFailureAlsoStartsInventoryCompensationWithoutPaymentIdentity()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                10,
                20,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-validity-failed",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(20));

        await consumer.ConsumeAsync(
            CreateFailedEnvelope(
                setup,
                PaymentAuthorisationFailedV1.ReservationExpiredReason,
                now.AddSeconds(15)),
            cancellationToken);

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.CompensatingInventory,
            process.State);

        Assert.Equal(
            setup.Reservations.Count,
            (await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken)).Count);

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Failed, authorisation.Outcome);
        Assert.Null(authorisation.PaymentId);
        Assert.Null(authorisation.ProviderReference);
        Assert.Equal(PaymentAuthorisationFailedV1.ReservationExpiredReason, authorisation.Reason);
    }

    [Fact]
    public async Task IndeterminatePaymentPausesThenLaterAuthorisedOutcomeConfirms()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                10,
                30,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-indeterminate-authorised",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(30));

        await consumer.ConsumeAsync(
            CreateIndeterminateEnvelope(
                setup,
                now.AddSeconds(15)),
            cancellationToken);

        var paused =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.PaymentIndeterminate,
            paused.State);

        var pausedAuthorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(pausedAuthorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Indeterminate, pausedAuthorisation.Outcome);
        Assert.Null(pausedAuthorisation.ProviderReference);
        Assert.Empty(
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));

        await consumer.ConsumeAsync(
            CreateAuthorisedEnvelope(
                setup,
                now.AddSeconds(25)),
            cancellationToken);

        var confirmed =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.Confirmed,
            confirmed.State);
        Assert.Equal(
            OrderStatus.Confirmed,
            order.Status);

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Authorised, authorisation.Outcome);
        Assert.Equal(setup.PaymentId, authorisation.PaymentId);
        Assert.Equal("sim-auth-001", authorisation.ProviderReference);
        Assert.Equal(now.AddSeconds(25), authorisation.OutcomeAtUtc);
    }

    [Fact]
    public async Task WrongPaymentRequestIsRejectedWithoutChangingOrderingState()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                10,
                40,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-wrong-request",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(20));

        var invalid =
            CreateAuthorisedEnvelope(
                setup with
                {
                    PaymentRequestId = Guid.NewGuid()
                },
                now.AddSeconds(15));

        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () =>
                consumer.ConsumeAsync(
                    invalid,
                    cancellationToken));

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.AwaitingPayment,
            process.State);
        Assert.Equal(
            OrderStatus.Pending,
            order.Status);
        Assert.Empty(
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));

        Assert.Null(
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));
    }


    [Fact]
    public async Task AuthorisedPaymentAfterReservationDeadlineMovesToNeedsAttentionWithoutConfirming()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                11,
                0,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-authorised-after-expiry",
                cancellationToken);

        var handledAtUtc =
            now.AddMinutes(16);

        var consumer =
            CreateConsumer(
                connectionString,
                handledAtUtc);

        await consumer.ConsumeAsync(
            CreateAuthorisedEnvelope(
                setup,
                handledAtUtc),
            cancellationToken);

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.NeedsAttention,
            process.State);
        Assert.Equal(
            OrderStatus.Pending,
            order.Status);
        Assert.Empty(
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));

        // Payments' authorisation is still recorded so operators can see why the placement
        // needs attention: the money is authorised but the stock reservation lapsed.

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Authorised, authorisation.Outcome);
        Assert.Equal(setup.PaymentId, authorisation.PaymentId);

        Assert.Empty(
            await ReadCommitCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));
    }

    [Fact]
    public async Task ReconciliationExhaustionMovesIndeterminatePlacementToNeedsAttention()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                11,
                10,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-reconciliation-exhausted",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(30));

        await consumer.ConsumeAsync(
            CreateIndeterminateEnvelope(
                setup,
                now.AddSeconds(15)),
            cancellationToken);

        await consumer.ConsumeAsync(
            CreateNeedsAttentionEnvelope(
                setup,
                now.AddSeconds(25),
                reconciliationAttemptCount: 3),
            cancellationToken);

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.NeedsAttention,
            process.State);
        Assert.Equal(
            OrderStatus.Pending,
            order.Status);
        Assert.Empty(
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.NeedsAttention, authorisation.Outcome);
        Assert.Equal(
            PaymentAuthorisationNeedsAttentionV1.ReconciliationExhaustedReason,
            authorisation.Reason);
        Assert.Equal(3, authorisation.ReconciliationAttemptCount);
        Assert.Equal(now.AddSeconds(25), authorisation.OutcomeAtUtc);
    }

    [Fact]
    public async Task InventoryExpiryDuringIndeterminatePaymentNeedsAttentionThenDefiniteFailureReleasesRemainingStock()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                11,
                20,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-expiry-during-reconciliation",
                cancellationToken);

        var initialConsumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(30));

        await initialConsumer.ConsumeAsync(
            CreateIndeterminateEnvelope(
                setup,
                now.AddSeconds(15)),
            cancellationToken);

        var expiredReservation =
            setup.Reservations[0];

        var expiredAtUtc =
            now.AddMinutes(16);

        var expiryConsumer =
            CreateConsumer(
                connectionString,
                expiredAtUtc);

        await expiryConsumer.ConsumeAsync(
            CreateExpiredEnvelope(
                setup,
                expiredReservation,
                expiredAtUtc),
            cancellationToken);

        var needsAttention =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.NeedsAttention,
            needsAttention.State);

        Assert.Contains(
            needsAttention.Lines,
            line =>
                line.ReservationRequestId ==
                    expiredReservation.Command.RequestId &&
                line.State ==
                    OrderPlacementLineState.Expired);

        var failureConsumer =
            CreateConsumer(
                connectionString,
                expiredAtUtc.AddSeconds(10));

        await failureConsumer.ConsumeAsync(
            CreateFailedEnvelope(
                setup,
                PaymentAuthorisationFailedV1.DeclinedReason,
                expiredAtUtc.AddSeconds(5)),
            cancellationToken);

        var compensating =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.CompensatingInventory,
            compensating.State);

        Assert.Contains(
            compensating.Lines,
            line =>
                line.ReservationRequestId ==
                    expiredReservation.Command.RequestId &&
                line.State ==
                    OrderPlacementLineState.Expired);

        Assert.Single(
            compensating.Lines,
            line =>
                line.State ==
                    OrderPlacementLineState.AwaitingRelease);

        Assert.Single(
            await ReadReleaseCommandsAsync(
                connectionString,
                setup.OrderId,
                cancellationToken));
    }

    [Fact]
    public async Task AuthorisedOutcomeForDifferentPaymentIsRejectedWithoutChangingOrderingState()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                11,
                40,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-conflicting-identity",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(30));

        await consumer.ConsumeAsync(
            CreateIndeterminateEnvelope(
                setup,
                now.AddSeconds(15)),
            cancellationToken);

        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () =>
                consumer.ConsumeAsync(
                    CreateAuthorisedEnvelope(
                        setup with
                        {
                            PaymentId = Guid.NewGuid()
                        },
                        now.AddSeconds(25)),
                    cancellationToken));

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.PaymentIndeterminate,
            process.State);
        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Indeterminate, authorisation.Outcome);
        Assert.Equal(setup.PaymentId, authorisation.PaymentId);
    }

    [Fact]
    public async Task StaleIndeterminateOutcomeAfterAuthorisedTruthDoesNotDowngradeConfirmedOrder()
    {
        var cancellationToken =
            TestContext.Current.CancellationToken;

        await using var postgres =
            await StartPostgresAsync(
                cancellationToken);

        var connectionString =
            postgres.GetConnectionString();

        await ApplyMigrationsAsync(
            connectionString,
            cancellationToken);

        var now =
            new DateTimeOffset(
                2026,
                10,
                18,
                11,
                30,
                0,
                TimeSpan.Zero);

        var setup =
            await CreateAwaitingPaymentOrderAsync(
                connectionString,
                now,
                "payment-out-of-order-indeterminate",
                cancellationToken);

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(30));

        await consumer.ConsumeAsync(
            CreateAuthorisedEnvelope(
                setup,
                now.AddSeconds(25)),
            cancellationToken);

        await consumer.ConsumeAsync(
            CreateIndeterminateEnvelope(
                setup,
                now.AddSeconds(15)),
            cancellationToken);

        var process =
            await ReadProcessAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        var order =
            await ReadOrderAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.Confirmed,
            process.State);
        Assert.Equal(
            OrderStatus.Confirmed,
            order.Status);

        var authorisation =
            await ReadPaymentAuthorisationAsync(
                connectionString,
                setup.OrderId,
                cancellationToken);

        Assert.NotNull(authorisation);
        Assert.Equal(PaymentAuthorisationOutcome.Authorised, authorisation.Outcome);
        Assert.Equal(now.AddSeconds(25), authorisation.OutcomeAtUtc);
    }

    [Fact]
    public async Task FulfilmentCancellationCancelsOrderReleasesStockAndVoidsPaymentOnce()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var postgres = await StartPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await ApplyMigrationsAsync(connectionString, cancellationToken);

        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        var setup = await CreateAwaitingPaymentOrderAsync(connectionString, now, "order-cancellation", cancellationToken);
        var consumer = CreateConsumer(connectionString, now.AddMinutes(5));

        await consumer.ConsumeAsync(CreateAuthorisedEnvelope(setup, now.AddSeconds(15)), cancellationToken);

        var cancellationId = Guid.NewGuid();
        var cancelled = CreateCancelledEnvelope(setup.OrderId, cancellationId, now.AddMinutes(4));

        await consumer.ConsumeAsync(cancelled, cancellationToken);
        await consumer.ConsumeAsync(cancelled, cancellationToken);
        // A second publication of the same decision under a new message ID changes nothing either.
        await consumer.ConsumeAsync(
            CreateCancelledEnvelope(setup.OrderId, cancellationId, now.AddMinutes(4)), cancellationToken);

        var order = await ReadOrderAsync(connectionString, setup.OrderId, cancellationToken);
        var process = await ReadProcessAsync(connectionString, setup.OrderId, cancellationToken);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(OrderPlacementState.Cancelled, process.State);
        Assert.All(process.Lines, line => Assert.Equal(OrderPlacementLineState.AwaitingRelease, line.State));

        var releases = await ReadReleaseCommandsAsync(connectionString, setup.OrderId, cancellationToken);
        Assert.Equal(setup.Reservations.Count, releases.Count);
        Assert.All(releases, release => Assert.Equal(ReleaseInventoryReservationV1.CancellationReason, release.Reason));
        Assert.Equal(
            setup.Reservations.Select(reservation => reservation.ReservationId).Order(),
            releases.Select(release => release.ReservationId).Order());

        var voidCommand = Assert.Single(await ReadVoidCommandsAsync(connectionString, setup.OrderId, cancellationToken));
        Assert.Equal(cancellationId, voidCommand.RequestId);
        Assert.Equal(setup.PaymentId, voidCommand.PaymentId);

        foreach (var reservation in setup.Reservations)
        {
            await consumer.ConsumeAsync(
                new IntegrationMessageEnvelope(
                    Guid.NewGuid(),
                    InventoryReleasedV1.MessageType,
                    JsonSerializer.Serialize(
                        new InventoryReleasedV1(
                            reservation.Command.RequestId,
                            setup.OrderId,
                            reservation.ReservationId,
                            InventoryReleasedV1.CancellationReason,
                            now.AddMinutes(4)),
                        JsonSerializerOptions.Web),
                    now.AddMinutes(4),
                    setup.OrderId,
                    Guid.NewGuid()),
                cancellationToken);
        }

        process = await ReadProcessAsync(connectionString, setup.OrderId, cancellationToken);
        order = await ReadOrderAsync(connectionString, setup.OrderId, cancellationToken);

        Assert.Equal(OrderPlacementState.Cancelled, process.State);
        Assert.All(process.Lines, line => Assert.Equal(OrderPlacementLineState.Released, line.State));
        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public async Task FulfilmentCancellationBeforeConfirmationIsRejectedWithoutChangingOrderingState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var postgres = await StartPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await ApplyMigrationsAsync(connectionString, cancellationToken);

        var now = new DateTimeOffset(2026, 12, 7, 11, 0, 0, TimeSpan.Zero);
        var setup = await CreateAwaitingPaymentOrderAsync(connectionString, now, "order-cancellation-early", cancellationToken);
        var consumer = CreateConsumer(connectionString, now.AddMinutes(1));

        await Assert.ThrowsAsync<NonRetryableIntegrationMessageException>(
            () => consumer.ConsumeAsync(
                CreateCancelledEnvelope(setup.OrderId, Guid.NewGuid(), now.AddMinutes(1)), cancellationToken));

        Assert.Equal(OrderStatus.Pending, (await ReadOrderAsync(connectionString, setup.OrderId, cancellationToken)).Status);
        Assert.Equal(
            OrderPlacementState.AwaitingPayment,
            (await ReadProcessAsync(connectionString, setup.OrderId, cancellationToken)).State);
        Assert.Empty(await ReadReleaseCommandsAsync(connectionString, setup.OrderId, cancellationToken));
        Assert.Empty(await ReadVoidCommandsAsync(connectionString, setup.OrderId, cancellationToken));
    }

    private static IntegrationMessageEnvelope CreateCancelledEnvelope(
        Guid orderId, Guid cancellationId, DateTimeOffset cancelledAtUtc) =>
        new(
            Guid.NewGuid(),
            OrderFulfilmentCancelledV1.MessageType,
            JsonSerializer.Serialize(
                new OrderFulfilmentCancelledV1(orderId, cancellationId, cancelledAtUtc),
                JsonSerializerOptions.Web),
            cancelledAtUtc,
            orderId,
            cancellationId);

    private static async Task<IReadOnlyList<VoidPaymentV1>> ReadVoidCommandsAsync(
        string connectionString, Guid orderId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT payload::text
            FROM ordering.outbox_messages
            WHERE message_type = @message_type
              AND correlation_id = @order_id;
            """,
            connection);

        command.Parameters.AddWithValue("message_type", VoidPaymentV1.MessageType);
        command.Parameters.AddWithValue("order_id", orderId);

        var voids = new List<VoidPaymentV1>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            voids.Add(
                JsonSerializer.Deserialize<VoidPaymentV1>(reader.GetString(0), JsonSerializerOptions.Web) ??
                throw new InvalidOperationException("Void payment payload is empty."));
        }

        return voids;
    }

    private static OrderingInboundMessageConsumer CreateConsumer(
        string connectionString,
        DateTimeOffset now)
    {
        var timeProvider =
            new FixedTimeProvider(
                now);

        return new OrderingInboundMessageConsumer(
            new TestOrderingDbContextFactory(
                connectionString),
            timeProvider,
            new IOrderingInboundMessageRoute[]
            {
                new InventoryReservedInboundMessageRoute(
                    timeProvider),
                new InventoryExpiredInboundMessageRoute(
                    timeProvider),
                new PaymentAuthorisedInboundMessageRoute(
                    timeProvider),
                new PaymentAuthorisationFailedInboundMessageRoute(
                    timeProvider),
                new PaymentAuthorisationIndeterminateInboundMessageRoute(
                    timeProvider),
                new PaymentAuthorisationNeedsAttentionInboundMessageRoute(
                    timeProvider),
                new InventoryReleasedInboundMessageRoute(
                    timeProvider),
                new OrderFulfilmentCancelledInboundMessageRoute(
                    timeProvider)
            });
    }

    private static async Task<PaymentSetup> CreateAwaitingPaymentOrderAsync(
        string connectionString,
        DateTimeOffset now,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        Guid orderId;

        await using (var dbContext =
                     CreateDbContext(
                         connectionString))
        {
            var handler =
                new CreatePendingOrderHandler(
                    new EfOrderRepository(dbContext),
                    new EfOrderRequestRepository(dbContext),
                    new EfOrderPlacementProcessRepository(dbContext),
                    new EfOrderingUnitOfWork(dbContext),
                    new EfOrderingOutboxStore(dbContext),
                    new PostgresOrderNumberGenerator(dbContext),
                    new FixedTimeProvider(now));

            var result =
                await handler.HandleAsync(
                    new CreatePendingOrderCommand(
                        idempotencyKey,
                        new[]
                        {
                            new CreatePendingOrderLine(
                                "BIKE-001",
                                "Road Bike",
                                1,
                                1299.99m,
                                "GBP"),
                            new CreatePendingOrderLine(
                                "HELMET-001",
                                "Helmet",
                                1,
                                99.99m,
                                "GBP")
                        }),
                    cancellationToken);

            orderId =
                result.OrderId;
        }

        var reserveCommands =
            await ReadReserveCommandsAsync(
                connectionString,
                orderId,
                cancellationToken);

        var reservations =
            reserveCommands
                .Select(
                    command =>
                        new ReservationSetup(
                            command,
                            Guid.NewGuid()))
                .ToArray();

        var consumer =
            CreateConsumer(
                connectionString,
                now.AddSeconds(10));

        for (var index = 0; index < reservations.Length; index++)
        {
            var reservation =
                reservations[index];

            var reservedAtUtc =
                now.AddSeconds(
                    index + 1);

            await consumer.ConsumeAsync(
                new IntegrationMessageEnvelope(
                    Guid.NewGuid(),
                    InventoryReservedV1.MessageType,
                    JsonSerializer.Serialize(
                        new InventoryReservedV1(
                            reservation.Command.RequestId,
                            reservation.Command.OrderId,
                            reservation.Command.OrderLineId,
                            reservation.Command.SkuCode,
                            reservation.Command.Quantity,
                            reservation.ReservationId,
                            reservedAtUtc,
                            reservedAtUtc.AddMinutes(15)),
                        JsonSerializerOptions.Web),
                    reservedAtUtc,
                    orderId,
                    reservation.CommandMessageId),
                cancellationToken);
        }

        var process =
            await ReadProcessAsync(
                connectionString,
                orderId,
                cancellationToken);

        Assert.Equal(
            OrderPlacementState.AwaitingPayment,
            process.State);

        var paymentRequestId =
            process.PaymentAuthorisationRequestId ??
            throw new InvalidOperationException(
                "AwaitingPayment process is missing payment request identity.");

        return new PaymentSetup(
            orderId,
            paymentRequestId,
            Guid.NewGuid(),
            1399.98m,
            "GBP",
            reservations);
    }

    private static IntegrationMessageEnvelope CreateAuthorisedEnvelope(
        PaymentSetup setup,
        DateTimeOffset occurredAtUtc,
        Guid? messageId = null)
    {
        return new IntegrationMessageEnvelope(
            messageId ?? Guid.NewGuid(),
            PaymentAuthorisedV1.MessageType,
            JsonSerializer.Serialize(
                new PaymentAuthorisedV1(
                    setup.PaymentRequestId,
                    setup.OrderId,
                    setup.PaymentId,
                    setup.Amount,
                    setup.Currency,
                    "sim-auth-001",
                    occurredAtUtc),
                JsonSerializerOptions.Web),
            occurredAtUtc,
            setup.OrderId,
            setup.PaymentRequestId);
    }

    private static IntegrationMessageEnvelope CreateFailedEnvelope(
        PaymentSetup setup,
        string reason,
        DateTimeOffset occurredAtUtc,
        Guid? messageId = null)
    {
        var declined =
            string.Equals(
                reason,
                PaymentAuthorisationFailedV1.DeclinedReason,
                StringComparison.Ordinal);

        return new IntegrationMessageEnvelope(
            messageId ?? Guid.NewGuid(),
            PaymentAuthorisationFailedV1.MessageType,
            JsonSerializer.Serialize(
                new PaymentAuthorisationFailedV1(
                    setup.PaymentRequestId,
                    setup.OrderId,
                    declined
                        ? setup.PaymentId
                        : null,
                    setup.Amount,
                    setup.Currency,
                    reason,
                    declined
                        ? "sim-decline-001"
                        : null,
                    occurredAtUtc,
                    string.Equals(
                        reason,
                        PaymentAuthorisationFailedV1.ReservationValidityMissingReason,
                        StringComparison.Ordinal)
                        ? null
                        : occurredAtUtc.AddMinutes(-1)),
                JsonSerializerOptions.Web),
            occurredAtUtc,
            setup.OrderId,
            setup.PaymentRequestId);
    }

    private static IntegrationMessageEnvelope CreateIndeterminateEnvelope(
        PaymentSetup setup,
        DateTimeOffset occurredAtUtc)
    {
        return new IntegrationMessageEnvelope(
            Guid.NewGuid(),
            PaymentAuthorisationIndeterminateV1.MessageType,
            JsonSerializer.Serialize(
                new PaymentAuthorisationIndeterminateV1(
                    setup.PaymentRequestId,
                    setup.OrderId,
                    setup.PaymentId,
                    setup.Amount,
                    setup.Currency,
                    ProviderReference: null,
                    occurredAtUtc),
                JsonSerializerOptions.Web),
            occurredAtUtc,
            setup.OrderId,
            setup.PaymentRequestId);
    }


    private static IntegrationMessageEnvelope CreateNeedsAttentionEnvelope(
        PaymentSetup setup,
        DateTimeOffset occurredAtUtc,
        int reconciliationAttemptCount)
    {
        return new IntegrationMessageEnvelope(
            Guid.NewGuid(),
            PaymentAuthorisationNeedsAttentionV1.MessageType,
            JsonSerializer.Serialize(
                new PaymentAuthorisationNeedsAttentionV1(
                    setup.PaymentRequestId,
                    setup.OrderId,
                    setup.PaymentId,
                    setup.Amount,
                    setup.Currency,
                    ProviderReference: null,
                    PaymentAuthorisationNeedsAttentionV1.ReconciliationExhaustedReason,
                    reconciliationAttemptCount,
                    occurredAtUtc),
                JsonSerializerOptions.Web),
            occurredAtUtc,
            setup.OrderId,
            setup.PaymentRequestId);
    }

    private static IntegrationMessageEnvelope CreateExpiredEnvelope(
        PaymentSetup setup,
        ReservationSetup reservation,
        DateTimeOffset occurredAtUtc)
    {
        return new IntegrationMessageEnvelope(
            Guid.NewGuid(),
            InventoryExpiredV1.MessageType,
            JsonSerializer.Serialize(
                new InventoryExpiredV1(
                    reservation.Command.RequestId,
                    setup.OrderId,
                    reservation.ReservationId,
                    occurredAtUtc),
                JsonSerializerOptions.Web),
            occurredAtUtc,
            setup.OrderId,
            reservation.CommandMessageId);
    }

    private static async Task<IReadOnlyList<ReserveCommandRow>> ReadReserveCommandsAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var rows =
            new List<ReserveCommandRow>();

        await using var connection =
            new NpgsqlConnection(
                connectionString);

        await connection.OpenAsync(
            cancellationToken);

        await using var command =
            new NpgsqlCommand(
                """
                SELECT
                    message_id,
                    payload::text
                FROM ordering.outbox_messages
                WHERE message_type = 'inventory.command.reserve.v1'
                  AND correlation_id = @order_id
                ORDER BY occurred_at_utc, message_id;
                """,
                connection);

        command.Parameters.AddWithValue(
            "order_id",
            orderId);

        await using var reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            var payload =
                JsonSerializer.Deserialize<ReserveInventoryV1>(
                    reader.GetString(1),
                    JsonSerializerOptions.Web);

            Assert.NotNull(
                payload);

            rows.Add(
                new ReserveCommandRow(
                    reader.GetGuid(0),
                    payload));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<IntegrationMessageEnvelope>> ReadOrderConfirmedEventsAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var events =
            new List<IntegrationMessageEnvelope>();

        await using var connection =
            new NpgsqlConnection(
                connectionString);

        await connection.OpenAsync(
            cancellationToken);

        await using var command =
            new NpgsqlCommand(
                """
                SELECT
                    message_id,
                    payload::text,
                    occurred_at_utc,
                    correlation_id,
                    causation_id
                FROM ordering.outbox_messages
                WHERE message_type = @message_type
                  AND correlation_id = @order_id
                ORDER BY occurred_at_utc, message_id;
                """,
                connection);

        command.Parameters.AddWithValue(
            "message_type",
            OrderConfirmedV1.MessageType);

        command.Parameters.AddWithValue(
            "order_id",
            orderId);

        await using var reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(
                new IntegrationMessageEnvelope(
                    reader.GetGuid(0),
                    OrderConfirmedV1.MessageType,
                    reader.GetString(1),
                    reader.GetFieldValue<DateTimeOffset>(2),
                    reader.GetGuid(3),
                    reader.IsDBNull(4)
                        ? null
                        : reader.GetGuid(4)));
        }

        return events;
    }

    private static async Task<IReadOnlyList<IntegrationMessageEnvelope>> ReadOrderCommercialSnapshotsAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var events =
            new List<IntegrationMessageEnvelope>();

        await using var connection =
            new NpgsqlConnection(
                connectionString);

        await connection.OpenAsync(
            cancellationToken);

        await using var command =
            new NpgsqlCommand(
                """
                SELECT
                    message_id,
                    payload::text,
                    occurred_at_utc,
                    correlation_id,
                    causation_id
                FROM ordering.outbox_messages
                WHERE message_type = @message_type
                  AND correlation_id = @order_id
                ORDER BY occurred_at_utc, message_id;
                """,
                connection);

        command.Parameters.AddWithValue(
            "message_type",
            OrderCommercialSnapshotV1.MessageType);

        command.Parameters.AddWithValue(
            "order_id",
            orderId);

        await using var reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        while (await reader.ReadAsync(
                   cancellationToken))
        {
            events.Add(
                new IntegrationMessageEnvelope(
                    reader.GetGuid(0),
                    OrderCommercialSnapshotV1.MessageType,
                    reader.GetString(1),
                    reader.GetFieldValue<DateTimeOffset>(2),
                    reader.GetGuid(3),
                    reader.IsDBNull(4)
                        ? null
                        : reader.GetGuid(4)));
        }

        return events;
    }

    private static async Task<IReadOnlyList<CommitInventoryReservationV1>> ReadCommitCommandsAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var commits = new List<CommitInventoryReservationV1>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT payload::text
            FROM ordering.outbox_messages
            WHERE message_type = 'inventory.command.commit.v1'
              AND correlation_id = @order_id
            ORDER BY occurred_at_utc, message_id;
            """,
            connection);

        command.Parameters.AddWithValue("order_id", orderId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            var commit = JsonSerializer.Deserialize<CommitInventoryReservationV1>(
                reader.GetString(0), JsonSerializerOptions.Web);

            Assert.NotNull(commit);
            commits.Add(commit);
        }

        return commits;
    }

    private static async Task<IReadOnlyList<ReleaseInventoryReservationV1>> ReadReleaseCommandsAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var releases =
            new List<ReleaseInventoryReservationV1>();

        await using var connection =
            new NpgsqlConnection(
                connectionString);

        await connection.OpenAsync(
            cancellationToken);

        await using var command =
            new NpgsqlCommand(
                """
                SELECT payload::text
                FROM ordering.outbox_messages
                WHERE message_type = 'inventory.command.release.v1'
                  AND correlation_id = @order_id
                ORDER BY occurred_at_utc, message_id;
                """,
                connection);

        command.Parameters.AddWithValue(
            "order_id",
            orderId);

        await using var reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            var release =
                JsonSerializer.Deserialize<ReleaseInventoryReservationV1>(
                    reader.GetString(0),
                    JsonSerializerOptions.Web);

            Assert.NotNull(
                release);

            releases.Add(
                release);
        }

        return releases;
    }

    private static async Task<OrderPaymentAuthorisation?> ReadPaymentAuthorisationAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        await using var dbContext =
            CreateDbContext(
                connectionString);

        return await new EfOrderPaymentAuthorisationRepository(dbContext)
            .GetByOrderIdAsync(
                new OrderId(orderId),
                cancellationToken);
    }

    private static async Task<OrderPlacementProcess> ReadProcessAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        await using var dbContext =
            CreateDbContext(
                connectionString);

        var process =
            await new EfOrderPlacementProcessRepository(
                dbContext)
                .GetByOrderIdAsync(
                    new OrderId(orderId),
                    cancellationToken);

        return Assert.IsType<OrderPlacementProcess>(
            process);
    }

    private static async Task<Order> ReadOrderAsync(
        string connectionString,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        await using var dbContext =
            CreateDbContext(
                connectionString);

        var order =
            await new EfOrderRepository(
                dbContext)
                .GetByIdAsync(
                    new OrderId(orderId),
                    cancellationToken);

        return Assert.IsType<Order>(
            order);
    }

    private static OrderingDbContext CreateDbContext(
        string connectionString)
    {
        var options =
            new DbContextOptionsBuilder<OrderingDbContext>()
                .UseNpgsql(
                    connectionString)
                .Options;

        return new OrderingDbContext(
            options);
    }

    private static async Task ApplyMigrationsAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        await using var dbContext =
            CreateDbContext(
                connectionString);

        await dbContext.Database.MigrateAsync(
            cancellationToken);
    }

    private static async Task<PostgreSqlContainer> StartPostgresAsync(
        CancellationToken cancellationToken)
    {
        var postgres =
            new PostgreSqlBuilder(
                "postgres:18-alpine")
                .WithDatabase(
                    "switchyard_ordering_payment_outcomes_test")
                .WithUsername(
                    "switchyard")
                .WithPassword(
                    "switchyard-test-only")
                .Build();

        await postgres.StartAsync(
            cancellationToken);

        return postgres;
    }

    private sealed record PaymentSetup(
        Guid OrderId,
        Guid PaymentRequestId,
        Guid PaymentId,
        decimal Amount,
        string Currency,
        IReadOnlyList<ReservationSetup> Reservations);

    private sealed record ReservationSetup(
        ReserveCommandRow Reserve,
        Guid ReservationId)
    {
        public ReserveInventoryV1 Command =>
            Reserve.Command;

        public Guid CommandMessageId =>
            Reserve.MessageId;
    }

    private sealed record ReserveCommandRow(
        Guid MessageId,
        ReserveInventoryV1 Command);

    private sealed class TestOrderingDbContextFactory :
        IDbContextFactory<OrderingDbContext>
    {
        private readonly string _connectionString;

        public TestOrderingDbContextFactory(
            string connectionString)
        {
            _connectionString =
                connectionString;
        }

        public OrderingDbContext CreateDbContext() =>
            OrderPlacementPaymentOutcomeTests.CreateDbContext(
                _connectionString);

        public Task<OrderingDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateDbContext());
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(
            DateTimeOffset utcNow)
        {
            _utcNow =
                utcNow;
        }

        public override DateTimeOffset GetUtcNow() =>
            _utcNow;
    }
}
