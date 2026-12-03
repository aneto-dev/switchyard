using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Switchyard.Api.Access;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Operations;
using Switchyard.Api.Ordering;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Switchyard.Api.Tests;

public sealed class CatalogueEndpointTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task ListsSeededProductsPublicly(string environment)
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_catalogue_api_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        var options = new DbContextOptionsBuilder<CatalogueDbContext>().UseNpgsql(connectionString).Options;

        await using (var dbContext = new CatalogueDbContext(options))
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken);

            var seed = await File.ReadAllTextAsync(
                Path.Combine(AppContext.BaseDirectory, "seed", "catalogue-demo.sql"), cancellationToken);

            await using var command = new NpgsqlCommand(seed, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);
                builder.ConfigureServices(services =>
                {
                    services.PostConfigure<OrderingDatabaseOptions>(
                        databaseOptions => databaseOptions.ConnectionString = connectionString);
                    services.PostConfigure<CatalogueDatabaseOptions>(
                        databaseOptions => databaseOptions.ConnectionString = connectionString);
                    services.PostConfigure<AccessDatabaseOptions>(
                        databaseOptions => databaseOptions.ConnectionString = connectionString);
                    services.PostConfigure<FulfilmentDatabaseOptions>(
                        databaseOptions => databaseOptions.ConnectionString = connectionString);
                    services.PostConfigure<ReturnsDatabaseOptions>(
                        databaseOptions => databaseOptions.ConnectionString = connectionString);
                });
            });
        using var client = application.CreateClient();

        var products = await client.GetFromJsonAsync<Product[]>("/api/catalogue/products", cancellationToken);

        Assert.NotNull(products);
        Assert.Equal(6, products.Length);

        var helmet = Assert.Single(products, product => product.Slug == "helmet");
        Assert.Equal("Helmet", helmet.Name);
        Assert.Collection(
            helmet.Variants,
            medium =>
            {
                Assert.Equal("HELMET-001", medium.SkuCode);
                Assert.Equal("Medium", medium.Name);
                Assert.Equal(99.99m, medium.UnitPriceAmount);
                Assert.Equal("GBP", medium.Currency);
            },
            large => Assert.Equal("HELMET-001-L", large.SkuCode));

        using var readiness = await client.GetAsync("/health/ready", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);
    }

    private sealed record Product(
        Guid ProductId, string Slug, string Name, string Description, IReadOnlyList<Variant> Variants);

    private sealed record Variant(
        Guid VariantId, string SkuCode, string Name, decimal UnitPriceAmount, string Currency);
}
