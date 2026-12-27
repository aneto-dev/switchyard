using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Switchyard.Api.Access;

// Signs every operations request in as a local agent, so operations-web works on a developer machine
// without an identity provider. Registered in Development only, and only when OperationsAuth is not set.
public sealed class LocalOperatorAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public LocalOperatorAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "local-operator"),
                new Claim(OperationsAccess.RoleClaimType, OperationsRoles.Agent)
            ],
            Scheme.Name,
            ClaimTypes.NameIdentifier,
            OperationsAccess.RoleClaimType);

        return Task.FromResult(
            AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
