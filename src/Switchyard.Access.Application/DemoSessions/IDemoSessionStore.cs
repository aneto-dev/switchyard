namespace Switchyard.Access.Application.DemoSessions;

public interface IDemoSessionStore
{
    Task AddAsync(DemoSession session, CancellationToken cancellationToken);

    Task<DemoSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken);
}
