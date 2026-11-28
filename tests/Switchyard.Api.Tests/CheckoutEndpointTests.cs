using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Ordering;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Switchyard.Ordering.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Switchyard.Api.Tests;

public sealed class CheckoutEndpointTests
{
    [Fact]
    public async Task PricesCheckoutFromCatalogueAndReplaysByIdempotencyKey()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();

        // Duplicate SKUs are merged; the client never sends names or prices.
        object[] lines =
        [
            new { skuCode = "BIKE-001-56", quantity = 1 },
            new { skuCode = "PUMP-001", quantity = 2 },
            new { skuCode = "PUMP-001", quantity = 1 }
        ];

        using var created = await PostCheckoutAsync(client, "basket-001", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var order = await created.Content.ReadFromJsonAsync<CheckoutResponse>(cancellationToken);

        Assert.NotNull(order);
        Assert.Equal("Pending", order.Status);
        Assert.Equal(1299.99m + 3 * 39.00m, order.TotalAmount);
        Assert.Equal("GBP", order.Currency);

        var detail = await client.GetFromJsonAsync<OrderDetail>(created.Headers.Location, cancellationToken);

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

        using var replay = await PostCheckoutAsync(client, "basket-001", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await replay.Content.ReadFromJsonAsync<CheckoutResponse>(cancellationToken);
        Assert.Equal(order.OrderId, replayed?.OrderId);

        // The original order was accepted at the old price, so a retry after a price change
        // with the same key is a conflict rather than a silent re-price.
        await ExecuteAsync(
            postgres.GetConnectionString(),
            "UPDATE catalogue.product_variants SET unit_price_amount = 42.00 WHERE sku_code = 'PUMP-001';",
            cancellationToken);

        using var repriced = await PostCheckoutAsync(client, "basket-001", lines, cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, repriced.StatusCode);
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

        using var response = await PostCheckoutAsync(
            client,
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
        Assert.Equal(0L, await CountAsync(postgres.GetConnectionString(), "ordering.orders", cancellationToken));
    }

    [Theory]
    [InlineData("""{"lines":[]}""", "basket-key", "lines")]
    [InlineData("""{"lines":[{"skuCode":"PUMP-001","quantity":0}]}""", "basket-key", "lines[0].quantity")]
    [InlineData("""{"lines":[{"skuCode":"PUMP-001","quantity":11}]}""", "basket-key", "lines[0].quantity")]
    [InlineData("""{"lines":[{"skuCode":"PUMP-001","quantity":6},{"skuCode":"PUMP-001","quantity":5}]}""", "basket-key", "lines[1].quantity")]
    [InlineData("""{"lines":[{"skuCode":" ","quantity":1}]}""", "basket-key", "lines[0].skuCode")]
    [InlineData("""{"lines":[{"skuCode":"PUMP-001","quantity":1}]}""", null, "idempotencyKey")]
    public async Task RejectsMalformedCheckoutBeforeTouchingTheDatabase(string json, string? key, string field)
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var application = CreateApplication("Host=localhost;Port=1;Database=unused;Username=unused;Password=unused");
        using var client = application.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/checkout")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };

        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> PostCheckoutAsync(
        HttpClient client, string key, object[] lines, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/checkout")
        {
            Content = JsonContent.Create(new { lines })
        };
        request.Headers.Add("Idempotency-Key", key);

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<PostgreSqlContainer> StartSeededPostgresAsync(CancellationToken cancellationToken)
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

        await ExecuteAsync(
            connectionString,
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "seed", "catalogue-demo.sql"), cancellationToken),
            cancellationToken);

        return postgres;
    }

    private static WebApplicationFactory<Program> CreateApplication(string connectionString)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureServices(services =>
                {
                    services.PostConfigure<OrderingDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<CatalogueDatabaseOptions>(options => options.ConnectionString = connectionString);
                });
            });
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> CountAsync(string connectionString, string table, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table};", connection);

        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private sealed record CheckoutResponse(
        Guid OrderId, string OrderNumber, string Status, decimal TotalAmount, string Currency, DateTimeOffset CreatedAtUtc);

    private sealed record OrderDetail(Guid OrderId, string OrderNumber, IReadOnlyList<OrderLine> Lines);

    private sealed record OrderLine(string SkuCode, string ProductName, int Quantity, decimal UnitPriceAmount);
}
