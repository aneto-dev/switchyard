using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Switchyard.Access.Infrastructure.Persistence;
using Switchyard.Api.Access;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Operations;
using Switchyard.Api.Ordering;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using Switchyard.Ordering.Infrastructure.Persistence;
using Switchyard.Returns.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Switchyard.Api.Tests;

public sealed class CheckoutEndpointTests
{
    [Fact]
    public async Task PricesCheckoutFromCatalogueRecordsTheOwnerAndReplaysByIdempotencyKey()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();
        var session = await StartSessionAsync(client, cancellationToken);

        // Duplicate SKUs are merged; the client never sends names or prices.
        object[] lines =
        [
            new { skuCode = "BIKE-001-56", quantity = 1 },
            new { skuCode = "PUMP-001", quantity = 2 },
            new { skuCode = "PUMP-001", quantity = 1 }
        ];

        using var created = await PostCheckoutAsync(client, session, "basket-001", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var order = await created.Content.ReadFromJsonAsync<CheckoutResponse>(cancellationToken);

        Assert.NotNull(order);
        Assert.Equal("Pending", order.Status);
        Assert.Equal(1299.99m + 3 * 39.00m, order.TotalAmount);
        Assert.Equal("GBP", order.Currency);

        // Location points at the owner's own order view, readable only with the same session.
        Assert.Equal($"/api/customer/orders/{order.OrderId:D}", created.Headers.Location?.OriginalString);

        using var detailRequest = new HttpRequestMessage(HttpMethod.Get, created.Headers.Location);
        detailRequest.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        using var detailResponse = await client.SendAsync(detailRequest, cancellationToken);
        var detail = await detailResponse.Content.ReadFromJsonAsync<OrderDetail>(cancellationToken);

        Assert.NotNull(detail);
        Assert.Collection(
            detail.Lines,
            bike =>
            {
                Assert.Equal("BIKE-001-56", bike.SkuCode);
                Assert.Equal("Road Bike (56 cm)", bike.ProductName);
                Assert.Equal(1, bike.Quantity);
                Assert.Equal(1299.99m, bike.UnitPriceAmount);
            },
            pump =>
            {
                Assert.Equal("PUMP-001", pump.SkuCode);
                Assert.Equal("Floor Pump", pump.ProductName);
                Assert.Equal(3, pump.Quantity);
                Assert.Equal(39.00m, pump.UnitPriceAmount);
            });

        // The order belongs to the session that placed it, by session ID, never by token.
        var sessionId = await QueryScalarAsync<Guid>(
            postgres.GetConnectionString(), "SELECT id FROM access.demo_sessions;", cancellationToken);

        Assert.Equal(
            $"demo:{sessionId:D}",
            await QueryScalarAsync<string>(
                postgres.GetConnectionString(),
                $"SELECT owner_reference FROM ordering.orders WHERE id = '{order.OrderId:D}';",
                cancellationToken));

        using var replay = await PostCheckoutAsync(client, session, "basket-001", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await replay.Content.ReadFromJsonAsync<CheckoutResponse>(cancellationToken);
        Assert.Equal(order.OrderId, replayed?.OrderId);

        // The original order was accepted at the old price, so a retry after a price change
        // with the same key is a conflict rather than a silent re-price.
        await ExecuteAsync(
            postgres.GetConnectionString(),
            "UPDATE catalogue.product_variants SET unit_price_amount = 42.00 WHERE sku_code = 'PUMP-001';",
            cancellationToken);

        using var repriced = await PostCheckoutAsync(client, session, "basket-001", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, repriced.StatusCode);
    }

    [Fact]
    public async Task AnotherSessionReusingAnIdempotencyKeyGetsAConflictNotTheOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();

        var owner = await StartSessionAsync(client, cancellationToken);
        var intruder = await StartSessionAsync(client, cancellationToken);
        object[] lines = [new { skuCode = "HELMET-001", quantity = 1 }];

        using var created = await PostCheckoutAsync(client, owner, "shared-key", lines, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var reused = await PostCheckoutAsync(client, intruder, "shared-key", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);

        var body = await reused.Content.ReadAsStringAsync(cancellationToken);
        Assert.DoesNotContain("orderId", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SW-", body, StringComparison.Ordinal);
        Assert.Equal(1L, await QueryScalarAsync<long>(postgres.GetConnectionString(), "SELECT count(*) FROM ordering.orders;", cancellationToken));
    }

    [Fact]
    public async Task CheckoutRequiresALiveDemoSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();
        object[] lines = [new { skuCode = "HELMET-001", quantity = 1 }];

        using var anonymous = await PostCheckoutAsync(client, token: null, "anonymous", lines, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var forged = await PostCheckoutAsync(client, "not-a-real-session-token", "forged", lines, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);

        var session = await StartSessionAsync(client, cancellationToken);

        await ExecuteAsync(
            postgres.GetConnectionString(),
            "UPDATE access.demo_sessions SET created_at_utc = now() - interval '2 days', " +
            "expires_at_utc = now() - interval '1 day';",
            cancellationToken);

        using var expired = await PostCheckoutAsync(client, session, "expired", lines, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);

        Assert.Equal(0L, await QueryScalarAsync<long>(postgres.GetConnectionString(), "SELECT count(*) FROM ordering.orders;", cancellationToken));
    }

    [Fact]
    public async Task RejectsSkusTheCatalogueCannotSell()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);

        await ExecuteAsync(
            postgres.GetConnectionString(),
            "UPDATE catalogue.product_variants SET is_active = FALSE WHERE sku_code = 'LIGHT-001';",
            cancellationToken);

        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();
        var session = await StartSessionAsync(client, cancellationToken);

        using var response = await PostCheckoutAsync(
            client,
            session,
            "basket-unavailable",
            [
                new { skuCode = "HELMET-001", quantity = 1 },
                new { skuCode = "LIGHT-001", quantity = 1 },
                new { skuCode = "NOT-A-SKU", quantity = 1 }
            ],
            cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        Assert.Contains("\"lines[1].skuCode\"", body, StringComparison.Ordinal);
        Assert.Contains("\"lines[2].skuCode\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("lines[0]", body, StringComparison.Ordinal);
        Assert.Equal(0L, await QueryScalarAsync<long>(postgres.GetConnectionString(), "SELECT count(*) FROM ordering.orders;", cancellationToken));
    }

    [Fact]
    public async Task RejectsMalformedCheckouts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();
        var session = await StartSessionAsync(client, cancellationToken);

        (string Json, string? Key, string Field)[] cases =
        [
            ("""{"lines":[]}""", "basket-key", "lines"),
            ("""{"lines":[{"skuCode":"PUMP-001","quantity":0}]}""", "basket-key", "lines[0].quantity"),
            ("""{"lines":[{"skuCode":"PUMP-001","quantity":11}]}""", "basket-key", "lines[0].quantity"),
            ("""{"lines":[{"skuCode":"PUMP-001","quantity":6},{"skuCode":"PUMP-001","quantity":5}]}""", "basket-key", "lines[1].quantity"),
            ("""{"lines":[{"skuCode":" ","quantity":1}]}""", "basket-key", "lines[0].skuCode"),
            ("""{"lines":[{"skuCode":"PUMP-001","quantity":1}]}""", null, "idempotencyKey")
        ];

        foreach (var (json, key, field) in cases)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/checkout")
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");

            if (key is not null)
            {
                request.Headers.Add("Idempotency-Key", key);
            }

            using var response = await client.SendAsync(request, cancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        }

        Assert.Equal(0L, await QueryScalarAsync<long>(postgres.GetConnectionString(), "SELECT count(*) FROM ordering.orders;", cancellationToken));
    }

    internal static async Task<string> StartSessionAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync("/api/demo-sessions", content: null, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var session = await response.Content.ReadFromJsonAsync<SessionResponse>(cancellationToken);

        Assert.NotNull(session);

        return session.Token;
    }

    [Fact]
    public async Task MessagesFromACheckoutCarryItsTrace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();
        var session = await StartSessionAsync(client, cancellationToken);
        client.DefaultRequestHeaders.Add("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");

        using var response = await PostCheckoutAsync(
            client, session, "traced", [new { skuCode = "PUMP-001", quantity = 1 }], cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        // The accepted event and the reservation command for the only line.
        Assert.Equal(2L, await QueryScalarAsync<long>(
            postgres.GetConnectionString(),
            "SELECT count(*) FROM ordering.outbox_messages WHERE trace_parent LIKE '00-0af7651916cd43dd8448eb211c80319c-%';",
            cancellationToken));
        Assert.Equal(2L, await QueryScalarAsync<long>(
            postgres.GetConnectionString(), "SELECT count(*) FROM ordering.outbox_messages;", cancellationToken));
    }

    internal static async Task<HttpResponseMessage> PostCheckoutAsync(
        HttpClient client, string? token, string key, object[] lines, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/checkout")
        {
            Content = JsonContent.Create(new { lines })
        };
        request.Headers.Add("Idempotency-Key", key);

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {token}");
        }

        return await client.SendAsync(request, cancellationToken);
    }

    internal static async Task<PostgreSqlContainer> StartSeededPostgresAsync(CancellationToken cancellationToken)
    {
        var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_checkout_api_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        await using (var ordering = new OrderingDbContext(
                         new DbContextOptionsBuilder<OrderingDbContext>().UseNpgsql(connectionString).Options))
        {
            await ordering.Database.MigrateAsync(cancellationToken);
        }

        await using (var catalogue = new CatalogueDbContext(
                         new DbContextOptionsBuilder<CatalogueDbContext>().UseNpgsql(connectionString).Options))
        {
            await catalogue.Database.MigrateAsync(cancellationToken);
        }

        await using (var fulfilment = new FulfilmentDbContext(
                         new DbContextOptionsBuilder<FulfilmentDbContext>().UseNpgsql(connectionString).Options))
        {
            await fulfilment.Database.MigrateAsync(cancellationToken);
        }

        await using (var returns = new ReturnsDbContext(
                         new DbContextOptionsBuilder<ReturnsDbContext>().UseNpgsql(connectionString).Options))
        {
            await returns.Database.MigrateAsync(cancellationToken);
        }

        await using (var access = new AccessDbContext(
                         new DbContextOptionsBuilder<AccessDbContext>().UseNpgsql(connectionString).Options))
        {
            await access.Database.MigrateAsync(cancellationToken);
        }

        await ExecuteAsync(
            connectionString,
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "seed", "catalogue-demo.sql"), cancellationToken),
            cancellationToken);

        return postgres;
    }

    internal static WebApplicationFactory<Program> CreateApplication(
        string connectionString, Action<IServiceCollection>? configure = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureServices(services =>
                {
                    services.PostConfigure<OrderingDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<CatalogueDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<AccessDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<FulfilmentDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<ReturnsDatabaseOptions>(options => options.ConnectionString = connectionString);
                    configure?.Invoke(services);
                });
            });
    }

    internal static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static async Task<T> QueryScalarAsync<T>(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);

        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private sealed record SessionResponse(string Token, DateTimeOffset ExpiresAtUtc);

    private sealed record CheckoutResponse(
        Guid OrderId, string OrderNumber, string Status, decimal TotalAmount, string Currency, DateTimeOffset CreatedAtUtc);

    private sealed record OrderDetail(Guid OrderId, string OrderNumber, IReadOnlyList<OrderLine> Lines);

    private sealed record OrderLine(string SkuCode, string ProductName, int Quantity, decimal UnitPriceAmount);
}
