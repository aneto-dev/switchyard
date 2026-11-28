using Microsoft.EntityFrameworkCore;
using Npgsql;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

public sealed class CatalogueProductQueriesTests
{
    private static readonly string SeedPath = Path.Combine(AppContext.BaseDirectory, "seed", "catalogue-demo.sql");

    [Fact]
    public async Task DemoSeedIsRepeatableAndListsSellableProducts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_catalogue_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        await using (var migrations = CreateDbContext(connectionString))
        {
            await migrations.Database.MigrateAsync(cancellationToken);
        }

        var seed = await File.ReadAllTextAsync(SeedPath, cancellationToken);

        await ExecuteAsync(connectionString, seed, cancellationToken);
        await ExecuteAsync(connectionString, seed, cancellationToken);

        Assert.Equal(6, await CountAsync(connectionString, "catalogue.products", cancellationToken));
        Assert.Equal(12, await CountAsync(connectionString, "catalogue.product_variants", cancellationToken));

        await using var dbContext = CreateDbContext(connectionString);
        var queries = new EfCatalogueProductQueries(dbContext);

        var products = await queries.ListSellableAsync(cancellationToken);

        Assert.Equal(
            ["Cycling Jersey", "Floor Pump", "Gravel Bike", "Helmet", "Light Set", "Road Bike"],
            products.Select(product => product.Name));

        var roadBike = Assert.Single(products, product => product.Slug == "road-bike");
        Assert.Equal(["BIKE-001", "BIKE-001-56", "BIKE-001-58"], roadBike.Variants.Select(variant => variant.SkuCode));
        Assert.Equal(["54 cm", "56 cm", "58 cm"], roadBike.Variants.Select(variant => variant.Name));
        Assert.Equal([1299.99m, 1299.99m, 1349.99m], roadBike.Variants.Select(variant => variant.UnitPriceAmount));
        Assert.All(roadBike.Variants, variant => Assert.Equal("GBP", variant.Currency));

        var priced = await queries.GetSellableVariantsAsync(["BIKE-001-56", "PUMP-001", "BIKE-001-56"], cancellationToken);

        Assert.Collection(
            priced.OrderBy(variant => variant.SkuCode, StringComparer.Ordinal),
            bike =>
            {
                Assert.Equal("BIKE-001-56", bike.SkuCode);
                Assert.Equal("Road Bike", bike.ProductName);
                Assert.Equal("56 cm", bike.VariantName);
                Assert.True(bike.ProductHasOptions);
                Assert.Equal(1299.99m, bike.UnitPriceAmount);
            },
            pump =>
            {
                Assert.Equal("PUMP-001", pump.SkuCode);
                Assert.False(pump.ProductHasOptions);
            });
    }

    [Fact]
    public async Task UnpublishedProductsAndInactiveVariantsAreNotSellable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_catalogue_visibility_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        await using (var migrations = CreateDbContext(connectionString))
        {
            await migrations.Database.MigrateAsync(cancellationToken);
        }

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO catalogue.products (id, slug, name, description, is_published) VALUES
                ('00000000-0000-4000-8000-000000000001', 'saddle', 'Saddle', 'Visible.', TRUE),
                ('00000000-0000-4000-8000-000000000002', 'prototype', 'Prototype', 'Not published.', FALSE),
                ('00000000-0000-4000-8000-000000000003', 'retired', 'Retired', 'No active variants.', TRUE);

            INSERT INTO catalogue.product_variants
                (id, product_id, position, sku_code, name, unit_price_amount, currency, is_active) VALUES
                ('00000000-0000-4000-8000-000000000011', '00000000-0000-4000-8000-000000000001', 0, 'SADDLE-S', 'Short', 75.00, 'GBP', TRUE),
                ('00000000-0000-4000-8000-000000000012', '00000000-0000-4000-8000-000000000001', 1, 'SADDLE-L', 'Long', 75.00, 'GBP', FALSE),
                ('00000000-0000-4000-8000-000000000013', '00000000-0000-4000-8000-000000000002', 0, 'PROTO-1', 'One', 10.00, 'GBP', TRUE),
                ('00000000-0000-4000-8000-000000000014', '00000000-0000-4000-8000-000000000003', 0, 'RETIRED-1', 'One', 10.00, 'GBP', FALSE);
            """,
            cancellationToken);

        await using var dbContext = CreateDbContext(connectionString);
        var products = await new EfCatalogueProductQueries(dbContext).ListSellableAsync(cancellationToken);

        var saddle = Assert.Single(products);
        Assert.Equal("saddle", saddle.Slug);
        Assert.Equal(["SADDLE-S"], saddle.Variants.Select(variant => variant.SkuCode));

        // Checkout pricing sees the same rules: only active variants of published products.
        var sellable = await new EfCatalogueProductQueries(dbContext).GetSellableVariantsAsync(
            ["SADDLE-S", "SADDLE-L", "PROTO-1", "RETIRED-1", "UNKNOWN"], cancellationToken);

        var onlySaddle = Assert.Single(sellable);
        Assert.Equal("SADDLE-S", onlySaddle.SkuCode);
        Assert.False(onlySaddle.ProductHasOptions);

        // SKUs are shared identity with Ordering and Inventory, so the catalogue rejects duplicates.
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            """
            INSERT INTO catalogue.product_variants
                (id, product_id, position, sku_code, name, unit_price_amount, currency, is_active)
            VALUES ('00000000-0000-4000-8000-000000000015', '00000000-0000-4000-8000-000000000003', 1,
                    'SADDLE-S', 'Copy', 10.00, 'GBP', TRUE);
            """,
            cancellationToken));

        Assert.Equal("ux_product_variants_sku_code", duplicate.ConstraintName);

        var unpriced = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            """
            INSERT INTO catalogue.product_variants
                (id, product_id, position, sku_code, name, unit_price_amount, currency, is_active)
            VALUES ('00000000-0000-4000-8000-000000000016', '00000000-0000-4000-8000-000000000003', 1,
                    'RETIRED-2', 'Free', 0, 'GBP', TRUE);
            """,
            cancellationToken));

        Assert.Equal("ck_product_variants_unit_price", unpriced.ConstraintName);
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

    private static CatalogueDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new CatalogueDbContext(options);
    }
}
