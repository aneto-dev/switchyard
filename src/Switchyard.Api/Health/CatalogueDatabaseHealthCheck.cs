using Microsoft.Extensions.Diagnostics.HealthChecks;
using Switchyard.Catalogue.Infrastructure.Persistence;

namespace Switchyard.Api.Health;

public sealed class CatalogueDatabaseHealthCheck : IHealthCheck
{
    private readonly IServiceScopeFactory _serviceScopeFactory;

    public CatalogueDatabaseHealthCheck(IServiceScopeFactory serviceScopeFactory)
    {
        _serviceScopeFactory = serviceScopeFactory ?? throw new ArgumentNullException(nameof(serviceScopeFactory));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await using var scope = _serviceScopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
        var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);

        return canConnect ? HealthCheckResult.Healthy()
                          : HealthCheckResult.Unhealthy("Catalogue database is unavailable.");
    }
}
