using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Switchyard.Access.Infrastructure.Persistence;

public sealed class AccessDbContextFactory : IDesignTimeDbContextFactory<AccessDbContext>
{
    private const string ConnectionStringEnvironmentVariable = "SWITCHYARD_ACCESS_CONNECTION_STRING";

    public AccessDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} before running Access EF Core design-time commands.");
        }

        var options = new DbContextOptionsBuilder<AccessDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new AccessDbContext(options);
    }
}
