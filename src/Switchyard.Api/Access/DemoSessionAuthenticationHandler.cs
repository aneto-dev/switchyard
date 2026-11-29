using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Switchyard.Access.Application.DemoSessions;

namespace Switchyard.Api.Access;

// Authenticates "Authorization: DemoSession <token>". customer-web holds the token in an httpOnly
// cookie and forwards it server-side, so the API itself never relies on cookies.
public sealed class DemoSessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "DemoSession";
    public const string OwnerClaimType = "switchyard:owner";

    private readonly DemoSessionService _sessions;

    public DemoSessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        DemoSessionService sessions)
        : base(options, logger, encoder)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        var prefix = $"{SchemeName} ";

        if (!header.StartsWith(prefix, StringComparison.Ordinal))
        {
            return AuthenticateResult.NoResult();
        }

        var session = await _sessions.AuthenticateAsync(header[prefix.Length..].Trim(), Context.RequestAborted);

        if (session is null)
        {
            // Same answer for unknown, tampered and expired tokens.
            return AuthenticateResult.Fail("Invalid or expired demo session.");
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, session.SessionId.ToString("D")),
                new Claim(OwnerClaimType, session.OwnerReference)
            ],
            SchemeName);

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
