using System.Security.Cryptography;
using System.Text;

namespace Switchyard.Access.Application.DemoSessions;

public sealed class DemoSessionService
{
    // Short-lived by design (ADR-0005): long enough to try the shop and follow an order.
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private const int TokenBytes = 32;
    private const int MaxTokenLength = 64;

    private readonly IDemoSessionStore _store;
    private readonly TimeProvider _timeProvider;

    public DemoSessionService(IDemoSessionStore store, TimeProvider timeProvider)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<IssuedDemoSession> IssueAsync(CancellationToken cancellationToken)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes))
                           .TrimEnd('=')
                           .Replace('+', '-')
                           .Replace('/', '_');
        var now = _timeProvider.GetUtcNow();
        var session = new DemoSession(Guid.NewGuid(), Hash(token), now, now.Add(Lifetime));

        await _store.AddAsync(session, cancellationToken);

        return new IssuedDemoSession(session.SessionId, token, session.ExpiresAtUtc);
    }

    // Returns null for unknown, malformed or expired tokens; callers treat all three the same.
    public async Task<DemoSession?> AuthenticateAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxTokenLength)
        {
            return null;
        }

        var session = await _store.FindByTokenHashAsync(Hash(token), cancellationToken);

        return session is not null && session.ExpiresAtUtc > _timeProvider.GetUtcNow() ? session : null;
    }

    // An expired session can never authenticate again, so it is removed as soon as it expires. Orders
    // it placed keep their owner reference; only the session's token hash goes.
    public Task<int> RemoveExpiredAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        return _store.DeleteExpiredAsync(_timeProvider.GetUtcNow(), batchSize, cancellationToken);
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
