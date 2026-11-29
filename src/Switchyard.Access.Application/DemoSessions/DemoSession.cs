namespace Switchyard.Access.Application.DemoSessions;

// Only the token's hash is stored, so the sessions table cannot be used to impersonate anyone.
public sealed record DemoSession(Guid SessionId, string TokenHash, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc)
{
    // The owner reference other contexts record. It names the session, never the token.
    public string OwnerReference => $"demo:{SessionId:D}";
}

public sealed record IssuedDemoSession(Guid SessionId, string Token, DateTimeOffset ExpiresAtUtc);
