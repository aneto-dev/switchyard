using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Switchyard.Api.Access;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Operations;
using Switchyard.Api.Ordering;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.Returns.Application.Operations;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

// Runs the real bearer-token validation outside Development. Only the provider's signing keys are
// local, in place of the ones the API would download from the authority.
public sealed class OperationsAccessTests
{
    private const string Authority = "https://operators.switchyard.test";
    private const string Audience = "switchyard-operations-api";
    private const string UnusedConnectionString = "Host=localhost;Port=1;Database=unused;Username=unused;Password=unused";

    private static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "test-key" };
    private static readonly RsaSecurityKey OtherKey = new(RSA.Create(2048)) { KeyId = "test-key" };

    [Fact]
    public async Task ReadersCanViewOrdersAndOnlyAgentsCanAct()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();

        var reader = CreateToken(OperationsRoles.Reader);
        var agent = CreateToken(OperationsRoles.Agent);

        Assert.Equal(HttpStatusCode.OK, await ListAsync(client, reader, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await ListAsync(client, agent, cancellationToken));

        foreach (var action in ActionPaths())
        {
            Assert.Equal(HttpStatusCode.Forbidden, await ActAsync(client, action, reader, cancellationToken));
            // Authorised, so the request reaches the endpoint, which does not know the order.
            Assert.Equal(HttpStatusCode.NotFound, await ActAsync(client, action, agent, cancellationToken));
        }

        // Each credential only works on its own side of the API.
        var session = await StartSessionAsync(client, cancellationToken);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await SendAsync(client, HttpMethod.Get, "/api/operations/orders", new("DemoSession", session), cancellationToken));
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await SendAsync(client, HttpMethod.Get, "/api/customer/orders", new("Bearer", agent), cancellationToken));
    }

    [Fact]
    public async Task OnlyAgentsAreOfferedActions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var order = new OneActionableOrder();

        using var application = CreateApplication(UnusedConnectionString).WithWebHostBuilder(
            builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IOperationsFulfilmentQueries>(order);
                services.AddSingleton<IOperationsReturnsQueries>(order);
            }));
        using var client = application.CreateClient();

        foreach (var resource in new[] { "fulfilment", "returns" })
        {
            var path = $"/api/operations/orders/{Guid.NewGuid():D}/{resource}";
            var forReader = await ReadActionsAsync(client, path, CreateToken(OperationsRoles.Reader), cancellationToken);
            var forAgent = await ReadActionsAsync(client, path, CreateToken(OperationsRoles.Agent), cancellationToken);

            Assert.Contains(forAgent, action => action is { Enabled: true, DisabledReason: null });
            Assert.Equal(forAgent.Length, forReader.Length);
            Assert.All(forReader, action =>
                Assert.Equal(new OfferedAction(false, "Your role can view orders but not act on them."), action));
        }
    }

    [Fact]
    public async Task RejectsMissingInvalidAndUnprivilegedTokens()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var application = CreateApplication(UnusedConnectionString);
        using var client = application.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, await ListAsync(client, null, cancellationToken));

        foreach (var action in ActionPaths())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await ActAsync(client, action, null, cancellationToken));
        }

        string[] invalid =
        [
            "not-a-token",
            CreateToken(OperationsRoles.Agent, key: OtherKey),
            CreateToken(OperationsRoles.Agent, issuer: "https://someone-else.test"),
            CreateToken(OperationsRoles.Agent, audience: "another-api"),
            CreateToken(OperationsRoles.Agent, expiresAtUtc: DateTime.UtcNow.AddHours(-1))
        ];

        foreach (var token in invalid)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await ListAsync(client, token, cancellationToken));
        }

        Assert.Equal(HttpStatusCode.Forbidden, await ListAsync(client, CreateToken(role: null), cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await ListAsync(client, CreateToken("Customer"), cancellationToken));
    }

    [Fact]
    public void EveryOperationsEndpointRequiresTheMatchingRole()
    {
        using var application = CreateApplication(UnusedConnectionString);

        var endpoints = application.Services.GetRequiredService<EndpointDataSource>().Endpoints
                                   .OfType<RouteEndpoint>()
                                   .Where(endpoint => endpoint.RoutePattern.RawText!.TrimStart('/')
                                                              .StartsWith("api/operations", StringComparison.Ordinal))
                                   .ToArray();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint =>
        {
            var methods = endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods;
            var expected = methods.All(HttpMethods.IsGet) ? OperationsAccess.ReadPolicy : OperationsAccess.ActPolicy;

            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), data => data.Policy == expected);
        });
    }

    [Fact]
    public async Task ConfiguredDevelopmentRequiresTokensToo()
    {
        using var application = CreateApplication(UnusedConnectionString, environment: "Development");
        using var client = application.CreateClient();

        Assert.Equal(
            HttpStatusCode.Unauthorized, await ListAsync(client, null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(Authority, "")]
    [InlineData("", Audience)]
    [InlineData("http://operators.switchyard.test", Audience)]
    [InlineData("operators.switchyard.test", Audience)]
    public void RefusesToStartWithIncompleteOrInsecureSettings(string authority, string audience)
    {
        using var application = CreateApplication(UnusedConnectionString, authority, audience);

        var exception = Assert.Throws<InvalidOperationException>(() => application.CreateClient());

        Assert.Contains("OperationsAuth:Authority", exception.Message, StringComparison.Ordinal);
    }

    private static async Task<OfferedAction[]> ReadActionsAsync(
        HttpClient client, string path, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = Bearer(token);
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<OfferedActions>(cancellationToken))!.Actions;
    }

    private static string[] ActionPaths()
    {
        var order = $"/api/operations/orders/{Guid.NewGuid():D}";

        return
        [
            $"{order}/fulfilment/prepare",
            $"{order}/fulfilment/shipments",
            $"{order}/fulfilment/shipments/{Guid.NewGuid():D}/dispatch",
            $"{order}/fulfilment/shipments/{Guid.NewGuid():D}/deliver",
            $"{order}/returns/requests",
            $"{order}/returns/requests/{Guid.NewGuid():D}/receipts"
        ];
    }

    private static Task<HttpStatusCode> ListAsync(HttpClient client, string? token, CancellationToken cancellationToken) =>
        SendAsync(client, HttpMethod.Get, "/api/operations/orders", Bearer(token), cancellationToken);

    private static Task<HttpStatusCode> ActAsync(
        HttpClient client, string path, string? token, CancellationToken cancellationToken) =>
        SendAsync(client, HttpMethod.Post, path, Bearer(token), cancellationToken);

    private static AuthenticationHeaderValue? Bearer(string? token) => token is null ? null : new("Bearer", token);

    private static async Task<HttpStatusCode> SendAsync(
        HttpClient client, HttpMethod method, string path, AuthenticationHeaderValue? credential,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = credential;

        if (method == HttpMethod.Post)
        {
            // Valid for every action; the fulfilment actions ignore the line and quantity.
            request.Content = JsonContent.Create(
                new { actionId = Guid.NewGuid(), orderLineId = Guid.NewGuid(), quantity = 1 });
        }

        using var response = await client.SendAsync(request, cancellationToken);

        return response.StatusCode;
    }

    private static string CreateToken(
        string? role, SecurityKey? key = null, string issuer = Authority, string audience = Audience,
        DateTime? expiresAtUtc = null)
    {
        var expires = expiresAtUtc ?? DateTime.UtcNow.AddMinutes(10);
        var claims = new List<Claim> { new("sub", "operator-1") };

        if (role is not null)
        {
            claims.Add(new Claim(OperationsAccess.RoleClaimType, role));
        }

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = expires.AddMinutes(-30),
            IssuedAt = expires.AddMinutes(-30),
            Expires = expires,
            SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256)
        });
    }

    private static WebApplicationFactory<Program> CreateApplication(
        string connectionString, string authority = Authority, string audience = Audience,
        string environment = "Production") =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);
                builder.UseSetting("OperationsAuth:Authority", authority);
                builder.UseSetting("OperationsAuth:Audience", audience);
                builder.ConfigureServices(services =>
                {
                    services.PostConfigure<OrderingDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<CatalogueDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<AccessDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<FulfilmentDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<ReturnsDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.Configure<JwtBearerOptions>(OperationsAccess.BearerScheme, options =>
                    {
                        var provider = new OpenIdConnectConfiguration { Issuer = Authority };
                        provider.SigningKeys.Add(SigningKey);
                        options.Configuration = provider;
                    });
                });
            });

    private sealed record OfferedActions(OfferedAction[] Actions);

    private sealed record OfferedAction(bool Enabled, string? DisabledReason);

    // One item still to prepare, and one delivered item that can be returned.
    private sealed class OneActionableOrder : IOperationsFulfilmentQueries, IOperationsReturnsQueries
    {
        Task<OperationsFulfilmentView?> IOperationsFulfilmentQueries.GetByOrderIdAsync(
            Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<OperationsFulfilmentView?>(new(
                orderId, FulfilmentRequestStatus.Pending, DateTimeOffset.UtcNow, Guid.NewGuid(),
                new(FulfilmentPaymentCaptureStatus.NotRequested, null, null, null, null),
                [new(Guid.NewGuid(), "PUMP-001", "Pump", 1, 0, 0)], [], [], []));

        Task<OperationsReturnsView?> IOperationsReturnsQueries.GetByOrderIdAsync(
            Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<OperationsReturnsView?>(new(orderId, [new(Guid.NewGuid(), 1, 0, 0)], []));
    }
}
