using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Switchyard.Api.Access;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

public sealed class CustomerCancellationEndpointTests
{
    [Fact]
    public async Task CustomerCancelsTheirOrderBeforeAnythingIsPrepared()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        using var application = CreateApplication(connectionString);
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var bob = await StartSessionAsync(client, cancellationToken);
        var orderId = await PlaceAsync(client, alice, cancellationToken);

        // Still being placed, so there is nothing to cancel yet.
        Assert.False((await GetOrderAsync(client, alice, orderId, cancellationToken)).CanCancel);
        await CancelAsync(client, alice, orderId, Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);

        await ConfirmIntoFulfilmentAsync(connectionString, orderId, cancellationToken);

        var confirmed = await GetOrderAsync(client, alice, orderId, cancellationToken);
        Assert.Equal("Confirmed", confirmed.State);
        Assert.True(confirmed.CanCancel);

        // Another session cannot see or cancel the order, and invalid requests change nothing.
        await CancelAsync(client, bob, orderId, Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
        await CancelAsync(client, null, orderId, Guid.NewGuid(), HttpStatusCode.Unauthorized, cancellationToken);
        await CancelAsync(client, alice, orderId, Guid.Empty, HttpStatusCode.BadRequest, cancellationToken);

        // Cancel, then replay the same form.
        var requestId = Guid.NewGuid();
        Assert.False((await CancelAsync(client, alice, orderId, requestId, HttpStatusCode.OK, cancellationToken))!.Replayed);
        Assert.True((await CancelAsync(client, alice, orderId, requestId, HttpStatusCode.OK, cancellationToken))!.Replayed);

        // Fulfilment has decided, so the customer sees it before Ordering catches up.
        var cancelled = await GetOrderAsync(client, alice, orderId, cancellationToken);
        Assert.Equal("Cancelled", cancelled.State);
        Assert.False(cancelled.CanCancel);

        // A second form is refused, and one event went out for Ordering to release stock and payment.
        await CancelAsync(client, alice, orderId, Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);
        Assert.Equal(1L, await QueryScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM fulfilment.outbox_messages WHERE message_type = 'fulfilment.event.order-cancelled.v1';",
            cancellationToken));
    }

    [Fact]
    public async Task OrdersCannotBeCancelledOncePreparationHasStarted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        using var application = CreateApplication(connectionString);
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var orderId = await PlaceAsync(client, alice, cancellationToken);

        await ConfirmIntoFulfilmentAsync(connectionString, orderId, cancellationToken);
        await ExecuteAsync(
            connectionString,
            $"UPDATE fulfilment.request_lines SET prepared_quantity = 1 WHERE order_id = '{orderId:D}';",
            cancellationToken);

        Assert.False((await GetOrderAsync(client, alice, orderId, cancellationToken)).CanCancel);

        using var response = await SendCancelAsync(client, alice, orderId, Guid.NewGuid(), cancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("started preparing", (await response.Content.ReadFromJsonAsync<Rejected>(cancellationToken))!.Reason);
    }

    [Fact]
    public async Task CancellationsAreRateLimitedPerSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(
            postgres.GetConnectionString(),
            services => services.PostConfigure<PublicDemoRateLimitOptions>(options => options.CancellationsPerMinute = 1));
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var bob = await StartSessionAsync(client, cancellationToken);
        var unknownOrder = Guid.NewGuid();

        await CancelAsync(client, alice, unknownOrder, Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
        await CancelAsync(client, alice, unknownOrder, Guid.NewGuid(), HttpStatusCode.TooManyRequests, cancellationToken);

        // The limit is per session, so another customer is unaffected.
        await CancelAsync(client, bob, unknownOrder, Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
    }

    // Stand-in for the Worker: the order is confirmed and Fulfilment has accepted it.
    private static Task ConfirmIntoFulfilmentAsync(string connectionString, Guid orderId, CancellationToken cancellationToken) =>
        ExecuteAsync(
            connectionString,
            $"""
            UPDATE ordering.orders SET status = 1 WHERE id = '{orderId:D}';
            INSERT INTO fulfilment.requests (order_id, order_number, status, confirmed_at_utc, payment_id)
                SELECT id, order_number, 0, now(), gen_random_uuid() FROM ordering.orders WHERE id = '{orderId:D}';
            INSERT INTO fulfilment.request_lines
                    (order_id, order_line_id, position, sku_code, product_name, quantity, prepared_quantity, cancelled_quantity)
                SELECT order_id, id, position, sku_code, product_name, quantity, 0, 0
                FROM ordering.order_lines WHERE order_id = '{orderId:D}';
            """,
            cancellationToken);

    private static async Task<Guid> PlaceAsync(HttpClient client, string session, CancellationToken cancellationToken)
    {
        using var response = await PostCheckoutAsync(
            client, session, "cancel-me", [new { skuCode = "PUMP-001", quantity = 2 }], cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Placed>(cancellationToken))!.OrderId;
    }

    private static async Task<Cancelled?> CancelAsync(
        HttpClient client, string? session, Guid orderId, Guid requestId, HttpStatusCode expected,
        CancellationToken cancellationToken)
    {
        using var response = await SendCancelAsync(client, session, orderId, requestId, cancellationToken);

        Assert.Equal(expected, response.StatusCode);

        return expected == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<Cancelled>(cancellationToken)
            : null;
    }

    private static Task<HttpResponseMessage> SendCancelAsync(
        HttpClient client, string? session, Guid orderId, Guid requestId, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/customer/orders/{orderId:D}/cancellation")
        {
            Content = JsonContent.Create(new { requestId })
        };

        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        }

        return client.SendAsync(request, cancellationToken);
    }

    private static async Task<OrderView> GetOrderAsync(
        HttpClient client, string session, Guid orderId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/customer/orders/{orderId:D}");
        request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<OrderView>(cancellationToken))!;
    }

    private sealed record Placed(Guid OrderId);

    private sealed record Cancelled(bool Replayed);

    private sealed record Rejected(string Reason);

    private sealed record OrderView(string State, bool CanCancel);
}
