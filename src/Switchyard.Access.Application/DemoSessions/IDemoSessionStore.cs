namespace Switchyard.Access.Application.DemoSessions;

public interface IDemoSessionStore
{
    Task AddAsync(DemoSession session, CancellationToken cancellationToken);

    Task<DemoSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken);

    // Deletes up to batchSize sessions that expired at or before the given time; returns how many.
    Task<int> DeleteExpiredAsync(DateTimeOffset expiredAtOrBeforeUtc, int batchSize, CancellationToken cancellationToken);
}
