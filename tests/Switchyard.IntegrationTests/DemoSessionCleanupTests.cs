using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Switchyard.Access.Application.DemoSessions;
using Switchyard.Access.Infrastructure.Persistence;
using Switchyard.Worker;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class DemoSessionCleanupTests
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RemovesOnlyExpiredSessionsInBatches()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartPostgresAsync(cancellationToken);
        var factory = new TestAccessDbContextFactory(postgres.GetConnectionString());

        await using (var dbContext = factory.CreateDbContext())
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        // Three sessions issued an hour apart, so they expire an hour apart too.
        var tokens = new List<string>();

        for (var hour = 0; hour < 3; hour++)
        {
            await using var dbContext = factory.CreateDbContext();
            var issued = await new DemoSessionService(
                    new EfDemoSessionStore(dbContext), new FixedTimeProvider(IssuedAt.AddHours(hour)))
                .IssueAsync(cancellationToken);
            tokens.Add(issued.Token);
        }

        // Just after the second session expired: the first two go, one per cycle, and the third stays.
        var now = new FixedTimeProvider(IssuedAt.AddHours(1).Add(DemoSessionService.Lifetime));
        var worker = new DemoSessionCleanupWorker(
            factory, new DemoSessionCleanupOptions(batchSize: 1, TimeSpan.FromMinutes(15)), now,
            NullLogger<DemoSessionCleanupWorker>.Instance);

        Assert.Equal(1, await worker.CleanUpAsync(cancellationToken));
        Assert.Equal(1, await worker.CleanUpAsync(cancellationToken));
        Assert.Equal(0, await worker.CleanUpAsync(cancellationToken));

        await using (var dbContext = factory.CreateDbContext())
        {
            var beforeExpiry = new DemoSessionService(
                new EfDemoSessionStore(dbContext), new FixedTimeProvider(IssuedAt));

            Assert.Null(await beforeExpiry.AuthenticateAsync(tokens[0], cancellationToken));
            Assert.Null(await beforeExpiry.AuthenticateAsync(tokens[1], cancellationToken));
            Assert.NotNull(await beforeExpiry.AuthenticateAsync(tokens[2], cancellationToken));
        }
    }

    private static async Task<PostgreSqlContainer> StartPostgresAsync(CancellationToken cancellationToken)
    {
        var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_access_cleanup_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);

        return postgres;
    }

    private sealed class TestAccessDbContextFactory(string connectionString) : IDbContextFactory<AccessDbContext>
    {
        public AccessDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<AccessDbContext>().UseNpgsql(connectionString).Options);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
