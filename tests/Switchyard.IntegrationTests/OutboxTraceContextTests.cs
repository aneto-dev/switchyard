using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using Switchyard.Inventory.Infrastructure.Persistence;
using Switchyard.Messaging;
using Switchyard.Ordering.Infrastructure.Persistence;
using Switchyard.Payments.Infrastructure.Persistence;
using Switchyard.Returns.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class OutboxTraceContextTests
{
    [Fact]
    public async Task EveryOutboxKeepsTheTraceOfTheWorkThatWroteTheMessage()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_outbox_trace_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        var connection = postgres.GetConnectionString();

        await VerifyAsync(new OrderingDbContext(Options<OrderingDbContext>(connection)), db => new EfOrderingOutboxStore(db));
        await VerifyAsync(new InventoryDbContext(Options<InventoryDbContext>(connection)), db => new EfInventoryOutboxStore(db));
        await VerifyAsync(new PaymentsDbContext(Options<PaymentsDbContext>(connection)), db => new EfPaymentsOutboxStore(db));
        await VerifyAsync(new FulfilmentDbContext(Options<FulfilmentDbContext>(connection)), db => new EfFulfilmentOutboxStore(db));
        await VerifyAsync(new ReturnsDbContext(Options<ReturnsDbContext>(connection)), db => new EfReturnsOutboxStore(db));
    }

    private static async Task VerifyAsync<TContext>(TContext dbContext, Func<TContext, IOutboxStore> createStore)
        where TContext : DbContext
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using (dbContext)
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
            var store = createStore(dbContext);
            var now = DateTimeOffset.UtcNow;
            var untraced = CreateMessage(now);
            var traced = CreateMessage(now);
            string expected;

            Activity.Current = null;
            await store.AddAsync(untraced, cancellationToken);

            using (var work = new Activity("work").SetIdFormat(ActivityIdFormat.W3C).Start())
            {
                expected = work.Id!;
                await store.AddAsync(traced, cancellationToken);
            }

            await dbContext.SaveChangesAsync(cancellationToken);

            var claimed = await store.ClaimPendingAsync(10, now.AddMinutes(1), TimeSpan.FromMinutes(1), cancellationToken);

            Assert.Equal(expected, claimed.Single(item => item.Message.MessageId == traced.MessageId).Message.TraceParent);
            Assert.Null(claimed.Single(item => item.Message.MessageId == untraced.MessageId).Message.TraceParent);
        }
    }

    private static IntegrationMessageEnvelope CreateMessage(DateTimeOffset now) =>
        new(Guid.NewGuid(), "test.traced.v1", "{}", now, Guid.NewGuid(), null);

    private static DbContextOptions<TContext> Options<TContext>(string connectionString)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>().UseNpgsql(connectionString).Options;
}
