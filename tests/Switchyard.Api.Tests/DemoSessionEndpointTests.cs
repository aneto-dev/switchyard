using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Switchyard.Api.Access;

namespace Switchyard.Api.Tests;

public sealed class DemoSessionEndpointTests
{
    [Fact]
    public async Task IssuesShortLivedSessionsAndStoresOnlyTheTokenHash()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await CheckoutEndpointTests.StartSeededPostgresAsync(cancellationToken);
        using var application = CheckoutEndpointTests.CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();

        var before = DateTimeOffset.UtcNow;
        using var response = await client.PostAsync("/api/demo-sessions", content: null, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var session = await response.Content.ReadFromJsonAsync<SessionResponse>(cancellationToken);

        Assert.NotNull(session);
        Assert.True(session.Token.Length >= 43, "Token should carry at least 256 bits.");
        Assert.InRange(session.ExpiresAtUtc, before.AddHours(24).AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(24));

        var storedHash = await CheckoutEndpointTests.QueryScalarAsync<string>(
            postgres.GetConnectionString(), "SELECT token_hash FROM access.demo_sessions;", cancellationToken);

        Assert.Matches("^[0-9a-f]{64}$", storedHash);
        Assert.DoesNotContain(session.Token, storedHash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionCreationIsRateLimitedPerClient()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await CheckoutEndpointTests.StartSeededPostgresAsync(cancellationToken);
        using var application = CheckoutEndpointTests.CreateApplication(
            postgres.GetConnectionString(),
            services => services.PostConfigure<PublicDemoRateLimitOptions>(options => options.DemoSessionsPerMinute = 2));
        using var client = application.CreateClient();

        using var first = await client.PostAsync("/api/demo-sessions", content: null, cancellationToken);
        using var second = await client.PostAsync("/api/demo-sessions", content: null, cancellationToken);
        using var third = await client.PostAsync("/api/demo-sessions", content: null, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal(
            2L,
            await CheckoutEndpointTests.QueryScalarAsync<long>(
                postgres.GetConnectionString(), "SELECT count(*) FROM access.demo_sessions;", cancellationToken));
    }

    private sealed record SessionResponse(string Token, DateTimeOffset ExpiresAtUtc);
}
