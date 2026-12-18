using Microsoft.EntityFrameworkCore;

namespace Switchyard.Access.Infrastructure.Persistence;

public sealed class AccessDbContext : DbContext
{
    public AccessDbContext(DbContextOptions<AccessDbContext> options)
        : base(options)
    {
    }

    internal DbSet<DemoSessionRecord> DemoSessions => Set<DemoSessionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var session = modelBuilder.Entity<DemoSessionRecord>();
        session.ToTable(
            "demo_sessions",
            "access",
            table =>
            {
                table.HasCheckConstraint("ck_demo_sessions_token_hash", "token_hash ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("ck_demo_sessions_expiry", "expires_at_utc > created_at_utc");
            });
        session.HasKey(record => record.Id).HasName("pk_demo_sessions");
        session.Property(record => record.Id).HasColumnName("id");
        session.Property(record => record.TokenHash).HasColumnName("token_hash").HasMaxLength(64).IsRequired();
        session.Property(record => record.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        session.Property(record => record.ExpiresAtUtc).HasColumnName("expires_at_utc").IsRequired();
        session.HasIndex(record => record.TokenHash).IsUnique().HasDatabaseName("ux_demo_sessions_token_hash");
        // The Worker's cleanup removes expired sessions in expiry order.
        session.HasIndex(record => record.ExpiresAtUtc).HasDatabaseName("ix_demo_sessions_expires_at_utc");
    }
}

internal sealed class DemoSessionRecord
{
    public Guid Id { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset ExpiresAtUtc { get; set; }
}
