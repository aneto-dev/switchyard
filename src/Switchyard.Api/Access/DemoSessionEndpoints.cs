using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Access.Application.DemoSessions;

namespace Switchyard.Api.Access;

public sealed record DemoSessionResponse(string Token, DateTimeOffset ExpiresAtUtc);

public static class DemoSessionEndpoints
{
    public const string CreateRateLimitPolicy = "demo-session-create";

    public static IEndpointRouteBuilder MapDemoSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapPost("/api/demo-sessions", CreateAsync)
                 .WithTags("Access")
                 .WithName("CreateDemoSession")
                 .RequireRateLimiting(CreateRateLimitPolicy);

        return endpoints;
    }

    private static async Task<Created<DemoSessionResponse>> CreateAsync(
        DemoSessionService sessions, CancellationToken cancellationToken)
    {
        var issued = await sessions.IssueAsync(cancellationToken);

        // The token is returned once and never stored in clear, so it cannot be fetched again.
        return TypedResults.Created((string?)null, new DemoSessionResponse(issued.Token, issued.ExpiresAtUtc));
    }
}
