using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Switchyard.Api.Access;

// The OIDC provider whose access tokens the operations endpoints accept (ADR-0004).
public sealed class OperationsAuthOptions
{
    public const string SectionName = "OperationsAuth";

    public string Authority { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;
}

public static class OperationsRoles
{
    public const string Reader = "OperationsReader";
    public const string Agent = "OperationsAgent";
}

public static class OperationsAccess
{
    public const string BearerScheme = "OperationsBearer";
    public const string LocalOperatorScheme = "LocalOperator";

    public const string ReadPolicy = "operations-read";
    public const string ActPolicy = "operations-act";

    // Entra puts app roles in the "roles" claim.
    public const string RoleClaimType = "roles";

    // Returns whether operators can be authenticated here. When they cannot, the caller must not map
    // the operations endpoints. Half a configuration is a mistake, so it stops start-up.
    public static bool AddOperationsAccess(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var options = configuration.GetSection(OperationsAuthOptions.SectionName).Get<OperationsAuthOptions>()
                      ?? new OperationsAuthOptions();
        var hasAuthority = !string.IsNullOrWhiteSpace(options.Authority);
        var hasAudience = !string.IsNullOrWhiteSpace(options.Audience);

        if (hasAuthority != hasAudience)
        {
            throw new InvalidOperationException(
                "OperationsAuth:Authority and OperationsAuth:Audience must be set together.");
        }

        if (hasAuthority)
        {
            AddBearerTokens(services, options);
            AddPolicies(services, BearerScheme);

            return true;
        }

        if (environment.IsDevelopment())
        {
            services.AddAuthentication()
                    .AddScheme<AuthenticationSchemeOptions, LocalOperatorAuthenticationHandler>(
                        LocalOperatorScheme, configureOptions: null);
            AddPolicies(services, LocalOperatorScheme);

            return true;
        }

        return false;
    }

    private static void AddBearerTokens(IServiceCollection services, OperationsAuthOptions options)
    {
        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) ||
            authority.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("OperationsAuth:Authority must be an absolute https URL.");
        }

        services.AddAuthentication().AddJwtBearer(BearerScheme, bearer =>
        {
            bearer.Authority = options.Authority;
            bearer.Audience = options.Audience;
            bearer.MapInboundClaims = false;
            bearer.TokenValidationParameters.RoleClaimType = RoleClaimType;
        });
    }

    // Each policy names its scheme, so a demo session is never considered on an operations endpoint.
    private static void AddPolicies(IServiceCollection services, string scheme) =>
        services.AddAuthorizationBuilder()
                .AddPolicy(ReadPolicy, policy => policy.AddAuthenticationSchemes(scheme)
                                                       .RequireRole(OperationsRoles.Reader, OperationsRoles.Agent))
                .AddPolicy(ActPolicy, policy => policy.AddAuthenticationSchemes(scheme)
                                                      .RequireRole(OperationsRoles.Agent));
}
