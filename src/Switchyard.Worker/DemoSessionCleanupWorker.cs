using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Switchyard.Access.Application.DemoSessions;
using Switchyard.Access.Infrastructure.Persistence;

namespace Switchyard.Worker;

// Removes expired demo sessions (ADR-0005). Sessions are rejected as soon as they expire, so this only
// keeps the table from growing; a missed or failed cycle changes nothing a customer can see.
public sealed partial class DemoSessionCleanupWorker : BackgroundService
{
    private readonly IDbContextFactory<AccessDbContext> _dbContextFactory;
    private readonly DemoSessionCleanupOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DemoSessionCleanupWorker> _logger;

    public DemoSessionCleanupWorker(
        IDbContextFactory<AccessDbContext> dbContextFactory,
        DemoSessionCleanupOptions options,
        TimeProvider timeProvider,
        ILogger<DemoSessionCleanupWorker> logger)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // Returns how many sessions were removed.
    public async Task<int> CleanUpAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await new DemoSessionService(new EfDemoSessionStore(dbContext), _timeProvider)
            .RemoveExpiredAsync(_options.BatchSize, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var drainImmediately = false;

            try
            {
                var removed = await CleanUpAsync(stoppingToken);

                // A full batch means there may be more; keep going without waiting.
                drainImmediately = removed >= _options.BatchSize;

                if (removed > 0)
                {
                    LogRemoved(_logger, removed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogCycleFailure(_logger, exception);
            }

            if (!drainImmediately)
            {
                await Task.Delay(_options.PollInterval, _timeProvider, stoppingToken);
            }
        }
    }

    [LoggerMessage(
        EventId = 1300,
        Level = LogLevel.Information,
        Message = "Removed {Removed} expired demo sessions.")]
    private static partial void LogRemoved(ILogger logger, int removed);

    [LoggerMessage(
        EventId = 1301,
        Level = LogLevel.Error,
        Message = "Demo session cleanup cycle failed.")]
    private static partial void LogCycleFailure(ILogger logger, Exception exception);
}
