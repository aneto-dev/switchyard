using Microsoft.EntityFrameworkCore;
using Switchyard.Access.Application.DemoSessions;

namespace Switchyard.Access.Infrastructure.Persistence;

public sealed class EfDemoSessionStore : IDemoSessionStore
{
    private readonly AccessDbContext _dbContext;

    public EfDemoSessionStore(AccessDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task AddAsync(DemoSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);

        _dbContext.DemoSessions.Add(new DemoSessionRecord
        {
            Id = session.SessionId,
            TokenHash = session.TokenHash,
            CreatedAtUtc = session.CreatedAtUtc,
            ExpiresAtUtc = session.ExpiresAtUtc
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<DemoSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken)
    {
        var record = await _dbContext.DemoSessions
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == tokenHash, cancellationToken);

        return record is null
            ? null
            : new DemoSession(record.Id, record.TokenHash, record.CreatedAtUtc, record.ExpiresAtUtc);
    }
}
