using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Switchyard.Catalogue.Infrastructure.Persistence;

public sealed class CatalogueDbContextFactory : IDesignTimeDbContextFactory<CatalogueDbContext>
{
    private const string ConnectionStringEnvironmentVariable = "SWITCHYARD_CATALOGUE_CONNECTION_STRING";

    public CatalogueDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} before running Catalogue EF Core design-time commands.");
        }

        var options = new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new CatalogueDbContext(options);
    }
}
