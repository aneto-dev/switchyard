using Microsoft.EntityFrameworkCore;
using Npgsql;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Switchyard.Inventory.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Switchyard.IntegrationTests;

// The demo seeds are maintained by hand, so these tests keep them consistent with each other
// and safe to re-run against a database that is already in use.
public sealed class DemoSeedTests
{
    [Fact]
    public async Task EveryCatalogueSkuHasStockAndReseedingLeavesLiveStockAlone()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("switchyard_demo_seed_test")
            .WithUsername("switchyard")
            .WithPassword("switchyard-test-only")
            .Build();

        await postgres.StartAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        await using (var catalogue = new CatalogueDbContext(
                         new DbContextOptionsBuilder<CatalogueDbContext>().UseNpgsql(connectionString).Options))
        {
            await catalogue.Database.MigrateAsync(cancellationToken);
        }

        await using (var inventory = new InventoryDbContext(
                         new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(connectionString).Options))
        {
            await inventory.Database.MigrateAsync(cancellationToken);
        }

        await ApplySeedsAsync(connectionString, cancellationToken);

        var missingStock = await QueryStringsAsync(
            connectionString,
            """
            SELECT v.sku_code
            FROM catalogue.product_variants v
            LEFT JOIN inventory.stock_items s ON s.sku_code = v.sku_code
            WHERE s.sku_code IS NULL
            ORDER BY v.sku_code;
            """,
            cancellationToken);

        Assert.Empty(missingStock);

        var stockWithoutProduct = await QueryStringsAsync(
            connectionString,
            """
            SELECT s.sku_code
            FROM inventory.stock_items s
            LEFT JOIN catalogue.product_variants v ON v.sku_code = s.sku_code
            WHERE v.sku_code IS NULL
            ORDER BY s.sku_code;
            """,
            cancellationToken);

        Assert.Empty(stockWithoutProduct);

        // Simulate a demo in progress: stock has moved and some is reserved.
        await ExecuteAsync(
            connectionString,
            "UPDATE inventory.stock_items SET on_hand_quantity = 17, reserved_quantity = 3 WHERE sku_code = 'PUMP-001';",
            cancellationToken);

        await ApplySeedsAsync(connectionString, cancellationToken);

        var pump = await QueryStringsAsync(
            connectionString,
            "SELECT on_hand_quantity || '/' || reserved_quantity FROM inventory.stock_items WHERE sku_code = 'PUMP-001';",
            cancellationToken);

        Assert.Equal(["17/3"], pump);
        Assert.Equal(
            ["12"],
            await QueryStringsAsync(connectionString, "SELECT count(*)::text FROM inventory.stock_items;", cancellationToken));
    }

    private static async Task ApplySeedsAsync(string connectionString, CancellationToken cancellationToken)
    {
        // Same order as scripts/seed-demo.ps1.
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "seed"), "*.sql")
                                      .Order(StringComparer.Ordinal))
        {
            await ExecuteAsync(connectionString, await File.ReadAllTextAsync(path, cancellationToken), cancellationToken);
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<List<string>> QueryStringsAsync(
        string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var values = new List<string>();

        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
