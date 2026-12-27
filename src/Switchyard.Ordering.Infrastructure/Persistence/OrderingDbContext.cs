using Microsoft.EntityFrameworkCore;

namespace Switchyard.Ordering.Infrastructure.Persistence;

public sealed class OrderingDbContext : DbContext
{
    public OrderingDbContext(DbContextOptions<OrderingDbContext> options)
        : base(options)
    {
    }

    internal DbSet<OrderRecord> Orders => Set<OrderRecord>();

    internal DbSet<OrderRequestRecord> OrderRequests => Set<OrderRequestRecord>();

    internal DbSet<OutboxMessageRecord> OutboxMessages => Set<OutboxMessageRecord>();

    internal DbSet<InboxMessageRecord> InboxMessages => Set<InboxMessageRecord>();

    internal DbSet<OrderPlacementProcessRecord> OrderPlacementProcesses =>
        Set<OrderPlacementProcessRecord>();

    internal DbSet<OrderPaymentAuthorisationRecord> OrderPaymentAuthorisations =>
        Set<OrderPaymentAuthorisationRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasSequence<long>("order_number_sequence", "ordering")
                    .StartsAt(100000L);

        var order = modelBuilder.Entity<OrderRecord>();
        order.ToTable(
            "orders",
            "ordering",
            table =>
            {
                table.HasCheckConstraint("ck_orders_order_number_not_blank", "btrim(order_number) <> ''");
                table.HasCheckConstraint("ck_orders_status", "status IN (0, 1, 2, 3)");
                table.HasCheckConstraint(
                    "ck_orders_owner_reference",
                    "owner_reference IS NULL OR owner_reference ~ '^[a-z]+:[^[:space:]]+$'");
            });
        order.HasKey(record => record.Id).HasName("pk_orders");
        order.Property(record => record.Id).HasColumnName("id");
        order.Property(record => record.OrderNumber).HasColumnName("order_number").IsRequired();
        order.Property(record => record.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        order.Property(record => record.Status).HasColumnName("status").HasConversion<int>().IsRequired();
        order.Property(record => record.OwnerReference).HasColumnName("owner_reference").HasMaxLength(100);
        order.HasIndex(record => record.OrderNumber).IsUnique().HasDatabaseName("ux_orders_order_number");
        // Back the operations recent-order list, with and without a status filter.
        order.HasIndex(record => new { record.CreatedAtUtc, record.Id })
             .HasDatabaseName("ix_orders_created_at_utc_id");
        order.HasIndex(record => new { record.Status, record.CreatedAtUtc, record.Id })
             .HasDatabaseName("ix_orders_status_created_at_utc_id");
        // Backs a customer's own order list.
        order.HasIndex(record => new { record.OwnerReference, record.CreatedAtUtc, record.Id })
             .HasDatabaseName("ix_orders_owner_reference_created_at_utc_id")
             .HasFilter("owner_reference IS NOT NULL");

        var line = modelBuilder.Entity<OrderLineRecord>();
        line.ToTable(
            "order_lines",
            "ordering",
            table =>
            {
                table.HasCheckConstraint("ck_order_lines_position", "position >= 0");
                table.HasCheckConstraint("ck_order_lines_sku_not_blank", "btrim(sku_code) <> ''");
                table.HasCheckConstraint("ck_order_lines_product_name_not_blank", "btrim(product_name) <> ''");
                table.HasCheckConstraint("ck_order_lines_quantity", "quantity > 0");
                table.HasCheckConstraint("ck_order_lines_unit_price", "unit_price_amount >= 0");
                table.HasCheckConstraint("ck_order_lines_currency", "char_length(currency) = 3");
            });
        line.HasKey(record => record.Id).HasName("pk_order_lines");
        line.Property(record => record.Id).HasColumnName("id");
        line.Property(record => record.OrderId).HasColumnName("order_id");
        line.Property(record => record.Position).HasColumnName("position");
        line.Property(record => record.SkuCode).HasColumnName("sku_code").IsRequired();
        line.Property(record => record.ProductName).HasColumnName("product_name").IsRequired();
        line.Property(record => record.Quantity).HasColumnName("quantity");
        line.Property(record => record.UnitPriceAmount).HasColumnName("unit_price_amount").HasColumnType("numeric");
        line.Property(record => record.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        line.HasIndex(record => new { record.OrderId, record.Position })
            .IsUnique()
            .HasDatabaseName("ux_order_lines_order_id_position");

        order.HasMany(record => record.Lines)
             .WithOne()
             .HasForeignKey(record => record.OrderId)
             .OnDelete(DeleteBehavior.Cascade);

        var orderRequest = modelBuilder.Entity<OrderRequestRecord>();
        orderRequest.ToTable(
            "order_requests",
            "ordering",
            table =>
            {
                table.HasCheckConstraint(
                    "ck_order_requests_idempotency_key_not_blank",
                    "btrim(idempotency_key) <> ''");
                table.HasCheckConstraint(
                    "ck_order_requests_request_fingerprint",
                    "char_length(request_fingerprint) = 64");
            });
        orderRequest.HasKey(record => record.IdempotencyKey).HasName("pk_order_requests");
        orderRequest.Property(record => record.IdempotencyKey)
                    .HasColumnName("idempotency_key")
                    .HasMaxLength(128);
        orderRequest.Property(record => record.RequestFingerprint)
                    .HasColumnName("request_fingerprint")
                    .HasMaxLength(64)
                    .IsRequired();
        orderRequest.Property(record => record.OrderId).HasColumnName("order_id");
        orderRequest.Property(record => record.AcceptedAtUtc)
                    .HasColumnName("accepted_at_utc")
                    .IsRequired();
        orderRequest.HasIndex(record => record.OrderId)
                    .IsUnique()
                    .HasDatabaseName("ux_order_requests_order_id");
        orderRequest.HasOne<OrderRecord>()
                    .WithOne()
                    .HasForeignKey<OrderRequestRecord>(record => record.OrderId)
                    .OnDelete(DeleteBehavior.Restrict);

        var placementProcess = modelBuilder.Entity<OrderPlacementProcessRecord>();
        placementProcess.ToTable(
            "order_placement_processes",
            "ordering",
            table =>
            {
                table.HasCheckConstraint(
                    "ck_order_placement_process_state",
                    "state BETWEEN 0 AND 9");
                table.HasCheckConstraint(
                    "ck_order_placement_process_times",
                    "updated_at_utc >= started_at_utc");
            });
        placementProcess.HasKey(record => record.OrderId)
                        .HasName("pk_order_placement_processes");
        placementProcess.Property(record => record.OrderId)
                        .HasColumnName("order_id");
        placementProcess.Property(record => record.State)
                        .HasColumnName("state")
                        .HasConversion<int>()
                        .IsRequired();
        placementProcess.Property(record => record.StartedAtUtc)
                        .HasColumnName("started_at_utc")
                        .IsRequired();
        placementProcess.Property(record => record.UpdatedAtUtc)
                        .HasColumnName("updated_at_utc")
                        .IsRequired();
        placementProcess.Property(record => record.PaymentAuthorisationRequestId)
                        .HasColumnName("payment_authorisation_request_id");
        placementProcess.HasOne<OrderRecord>()
                        .WithOne()
                        .HasForeignKey<OrderPlacementProcessRecord>(
                            record => record.OrderId)
                        .OnDelete(DeleteBehavior.Cascade);

        var placementLine = modelBuilder.Entity<OrderPlacementLineRecord>();
        placementLine.ToTable(
            "order_placement_lines",
            "ordering",
            table =>
            {
                table.HasCheckConstraint(
                    "ck_order_placement_lines_sku",
                    "btrim(sku_code) <> ''");
                table.HasCheckConstraint(
                    "ck_order_placement_lines_quantity",
                    "quantity > 0");
                table.HasCheckConstraint(
                    "ck_order_placement_lines_state",
                    "state BETWEEN 0 AND 5");
                table.HasCheckConstraint(
                    "ck_order_placement_lines_reservation_shape",
                    "(state IN (0, 2) AND reservation_id IS NULL) OR " +
                    "(state IN (1, 3, 4, 5) AND reservation_id IS NOT NULL)");
                table.HasCheckConstraint(
                    "ck_order_placement_lines_reservation_expiry_shape",
                    "reservation_expires_at_utc IS NULL OR reservation_id IS NOT NULL");
            });
        placementLine.HasKey(record => new
        {
            record.OrderId,
            record.OrderLineId
        })
                     .HasName("pk_order_placement_lines");
        placementLine.Property(record => record.OrderId)
                     .HasColumnName("order_id");
        placementLine.Property(record => record.OrderLineId)
                     .HasColumnName("order_line_id");
        placementLine.Property(record => record.ReservationRequestId)
                     .HasColumnName("reservation_request_id");
        placementLine.Property(record => record.SkuCode)
                     .HasColumnName("sku_code")
                     .IsRequired();
        placementLine.Property(record => record.Quantity)
                     .HasColumnName("quantity");
        placementLine.Property(record => record.State)
                     .HasColumnName("state")
                     .HasConversion<int>()
                     .IsRequired();
        placementLine.Property(record => record.ReservationId)
                     .HasColumnName("reservation_id");
        placementLine.Property(record => record.ReservationExpiresAtUtc)
                     .HasColumnName("reservation_expires_at_utc");
        placementLine.HasIndex(record => record.ReservationRequestId)
                     .IsUnique()
                     .HasDatabaseName(
                         "ux_order_placement_lines_reservation_request_id");
        placementProcess.HasMany(record => record.Lines)
                        .WithOne()
                        .HasForeignKey(record => record.OrderId)
                        .OnDelete(DeleteBehavior.Cascade);

        var paymentAuthorisation = modelBuilder.Entity<OrderPaymentAuthorisationRecord>();
        paymentAuthorisation.ToTable(
            "order_payment_authorisations",
            "ordering",
            table =>
            {
                table.HasCheckConstraint("ck_order_payment_authorisations_outcome", "outcome BETWEEN 0 AND 3");
                table.HasCheckConstraint("ck_order_payment_authorisations_amount", "amount >= 0");
                table.HasCheckConstraint("ck_order_payment_authorisations_currency", "char_length(currency) = 3");
                // Only a failed authorisation can lack a payment: Payments may reject the
                // request before creating one.
                table.HasCheckConstraint(
                    "ck_order_payment_authorisations_payment_shape",
                    "payment_id IS NOT NULL OR outcome = 3");
                table.HasCheckConstraint(
                    "ck_order_payment_authorisations_attempts",
                    "reconciliation_attempt_count IS NULL OR reconciliation_attempt_count >= 0");
            });
        paymentAuthorisation.HasKey(record => record.OrderId).HasName("pk_order_payment_authorisations");
        paymentAuthorisation.Property(record => record.OrderId).HasColumnName("order_id");
        paymentAuthorisation.Property(record => record.RequestId).HasColumnName("request_id");
        paymentAuthorisation.Property(record => record.PaymentId).HasColumnName("payment_id");
        paymentAuthorisation.Property(record => record.Outcome)
                            .HasColumnName("outcome")
                            .HasConversion<int>()
                            .IsRequired();
        paymentAuthorisation.Property(record => record.Amount).HasColumnName("amount").HasColumnType("numeric");
        paymentAuthorisation.Property(record => record.Currency)
                            .HasColumnName("currency")
                            .HasMaxLength(3)
                            .IsRequired();
        paymentAuthorisation.Property(record => record.ProviderReference)
                            .HasColumnName("provider_reference")
                            .HasMaxLength(100);
        paymentAuthorisation.Property(record => record.Reason).HasColumnName("reason").HasMaxLength(100);
        paymentAuthorisation.Property(record => record.ReconciliationAttemptCount)
                            .HasColumnName("reconciliation_attempt_count");
        paymentAuthorisation.Property(record => record.OutcomeAtUtc).HasColumnName("outcome_at_utc").IsRequired();
        paymentAuthorisation.Property(record => record.RecordedAtUtc).HasColumnName("recorded_at_utc").IsRequired();
        paymentAuthorisation.HasIndex(record => record.RequestId)
                            .IsUnique()
                            .HasDatabaseName("ux_order_payment_authorisations_request_id");
        paymentAuthorisation.HasOne<OrderPlacementProcessRecord>()
                            .WithOne()
                            .HasForeignKey<OrderPaymentAuthorisationRecord>(record => record.OrderId)
                            .HasConstraintName("FK_order_payment_authorisations_order_placement_processes")
                            .OnDelete(DeleteBehavior.Cascade);

        var outbox = modelBuilder.Entity<OutboxMessageRecord>();
        outbox.ToTable(
            "outbox_messages",
            "ordering",
            table =>
            {
                table.HasCheckConstraint(
                    "ck_ordering_outbox_message_type",
                    "btrim(message_type) <> ''");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_delivery_attempt_count",
                    "delivery_attempt_count >= 0");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_attempt_shape",
                    "(delivery_attempt_count = 0 AND last_attempt_at_utc IS NULL) OR " +
                    "(delivery_attempt_count > 0 AND last_attempt_at_utc IS NOT NULL)");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_lock_shape",
                    "(lock_token IS NULL AND locked_until_utc IS NULL) OR " +
                    "(lock_token IS NOT NULL AND locked_until_utc IS NOT NULL)");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_available_time",
                    "available_at_utc >= occurred_at_utc");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_lock_time",
                    "locked_until_utc IS NULL OR last_attempt_at_utc IS NOT NULL");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_published_time",
                    "published_at_utc IS NULL OR published_at_utc >= occurred_at_utc");
                table.HasCheckConstraint(
                    "ck_ordering_outbox_published_not_locked",
                    "published_at_utc IS NULL OR (lock_token IS NULL AND locked_until_utc IS NULL)");
            });
        outbox.HasKey(record => record.MessageId)
              .HasName("pk_ordering_outbox_messages");
        outbox.Property(record => record.MessageId)
              .HasColumnName("message_id");
        outbox.Property(record => record.MessageType)
              .HasColumnName("message_type")
              .HasMaxLength(200)
              .IsRequired();
        outbox.Property(record => record.PayloadJson)
              .HasColumnName("payload")
              .HasColumnType("jsonb")
              .IsRequired();
        outbox.Property(record => record.OccurredAtUtc)
              .HasColumnName("occurred_at_utc")
              .IsRequired();
        outbox.Property(record => record.CorrelationId)
              .HasColumnName("correlation_id");
        outbox.Property(record => record.CausationId)
              .HasColumnName("causation_id");
        outbox.Property(record => record.AvailableAtUtc)
              .HasColumnName("available_at_utc")
              .IsRequired();
        outbox.Property(record => record.DeliveryAttemptCount)
              .HasColumnName("delivery_attempt_count")
              .HasDefaultValue(0)
              .IsRequired();
        outbox.Property(record => record.LastAttemptAtUtc)
              .HasColumnName("last_attempt_at_utc");
        outbox.Property(record => record.LockToken)
              .HasColumnName("lock_token");
        outbox.Property(record => record.LockedUntilUtc)
              .HasColumnName("locked_until_utc");
        outbox.Property(record => record.PublishedAtUtc)
              .HasColumnName("published_at_utc");
        outbox.Property(record => record.LastError)
              .HasColumnName("last_error")
              .HasMaxLength(200);
        outbox.Property(record => record.TraceParent)
              .HasColumnName("trace_parent")
              .HasMaxLength(55);
        outbox.HasIndex(record => new
        {
            record.AvailableAtUtc,
            record.LockedUntilUtc,
            record.OccurredAtUtc
        })
              .HasDatabaseName("ix_ordering_outbox_due")
              .HasFilter("published_at_utc IS NULL");
        // The operations view reads an order's messages by correlation.
        outbox.HasIndex(record => new { record.CorrelationId, record.OccurredAtUtc })
              .HasDatabaseName("ix_ordering_outbox_correlation");

        var inbox = modelBuilder.Entity<InboxMessageRecord>();
        inbox.ToTable(
            "inbox_messages",
            "ordering",
            table =>
            {
                table.HasCheckConstraint(
                    "ck_ordering_inbox_consumer_name",
                    "btrim(consumer_name) <> ''");
                table.HasCheckConstraint(
                    "ck_ordering_inbox_message_type",
                    "btrim(message_type) <> ''");
                table.HasCheckConstraint(
                    "ck_ordering_inbox_payload_hash",
                    "char_length(payload_hash) = 64");
                table.HasCheckConstraint(
                    "ck_ordering_inbox_processed_time",
                    "processed_at_utc >= received_at_utc");
            });
        inbox.HasKey(record => new
        {
            record.ConsumerName,
            record.MessageId
        })
             .HasName("pk_ordering_inbox_messages");
        inbox.Property(record => record.ConsumerName)
             .HasColumnName("consumer_name")
             .HasMaxLength(200)
             .IsRequired();
        inbox.Property(record => record.MessageId)
             .HasColumnName("message_id");
        inbox.Property(record => record.MessageType)
             .HasColumnName("message_type")
             .HasMaxLength(200)
             .IsRequired();
        inbox.Property(record => record.PayloadHash)
             .HasColumnName("payload_hash")
             .HasMaxLength(64)
             .IsRequired();
        inbox.Property(record => record.OccurredAtUtc)
             .HasColumnName("occurred_at_utc")
             .IsRequired();
        inbox.Property(record => record.CorrelationId)
             .HasColumnName("correlation_id");
        inbox.Property(record => record.CausationId)
             .HasColumnName("causation_id");
        inbox.Property(record => record.ReceivedAtUtc)
             .HasColumnName("received_at_utc")
             .IsRequired();
        inbox.Property(record => record.ProcessedAtUtc)
             .HasColumnName("processed_at_utc")
             .IsRequired();
        inbox.HasIndex(record => new
        {
            record.ConsumerName,
            record.ProcessedAtUtc
        })
             .HasDatabaseName("ix_ordering_inbox_consumer_processed");
    }
}
