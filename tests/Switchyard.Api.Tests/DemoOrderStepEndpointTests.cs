using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Switchyard.Api.Access;
using Switchyard.Api.Customer;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

public sealed class DemoOrderStepEndpointTests
{
    [Fact]
    public async Task VisitorMovesTheirOwnOrderThroughDeliveryAndReturn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        using var application = CreateApplication(connectionString, Enable);
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var bob = await StartSessionAsync(client, cancellationToken);
        var orderId = await PlaceAsync(client, alice, cancellationToken);

        // Still being placed: there is nothing for a person to do.
        Assert.Null(await NextAsync(client, alice, orderId, cancellationToken));
        await TakeAsync(client, alice, orderId, "Pack", HttpStatusCode.Conflict, cancellationToken);

        await ConfirmAsync(connectionString, orderId, cancellationToken);
        Assert.Equal("Pack", await NextAsync(client, alice, orderId, cancellationToken));

        // Only the owner, only a known step, and only the next one.
        await TakeAsync(client, bob, orderId, "Pack", HttpStatusCode.NotFound, cancellationToken);
        await TakeAsync(client, null, orderId, "Pack", HttpStatusCode.Unauthorized, cancellationToken);
        await TakeAsync(client, alice, orderId, "Refund", HttpStatusCode.BadRequest, cancellationToken);
        await TakeAsync(client, alice, orderId, "0", HttpStatusCode.BadRequest, cancellationToken);
        await TakeAsync(client, alice, orderId, "Pack", HttpStatusCode.BadRequest, cancellationToken, Guid.Empty);
        await TakeAsync(client, alice, orderId, "Deliver", HttpStatusCode.Conflict, cancellationToken);
        Assert.Equal("Pack", await NextAsync(client, alice, orderId, cancellationToken));

        await TakeAsync(client, alice, orderId, "Pack", HttpStatusCode.OK, cancellationToken);
        Assert.Equal("Dispatch", await NextAsync(client, alice, orderId, cancellationToken));

        // The same button from a stale page does not act again or skip ahead.
        await TakeAsync(client, alice, orderId, "Pack", HttpStatusCode.Conflict, cancellationToken);

        await TakeAsync(client, alice, orderId, "Dispatch", HttpStatusCode.OK, cancellationToken);
        Assert.Equal("Deliver", await NextAsync(client, alice, orderId, cancellationToken));
        await TakeAsync(client, alice, orderId, "Deliver", HttpStatusCode.OK, cancellationToken);
        Assert.Null(await NextAsync(client, alice, orderId, cancellationToken));

        // The same events an operator would have caused, once each.
        Assert.Equal(DeliveredOrderMessages, await MessagesAsync(connectionString, cancellationToken));

        await RequestReturnAsync(client, alice, connectionString, orderId, cancellationToken);
        Assert.Equal("ReceiveReturn", await NextAsync(client, alice, orderId, cancellationToken));
        await TakeAsync(client, alice, orderId, "ReceiveReturn", HttpStatusCode.OK, cancellationToken);
        Assert.Null(await NextAsync(client, alice, orderId, cancellationToken));
        Assert.Equal(1L, await QueryScalarAsync<long>(
            connectionString, "SELECT count(*) FROM returns.return_receipts;", cancellationToken));
    }

    [Fact]
    public async Task SimultaneousClicksActOnce()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        using var application = CreateApplication(connectionString, Enable);
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var orderId = await PlaceAsync(client, alice, cancellationToken);
        await ConfirmAsync(connectionString, orderId, cancellationToken);

        foreach (var step in new[] { "Pack", "Dispatch", "Deliver" })
        {
            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(
                _ => SendAsync(client, alice, orderId, step, Guid.NewGuid(), cancellationToken)));

            Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.All(responses, response => Assert.Contains(
                response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        }

        Assert.Equal(1L, await QueryScalarAsync<long>(
            connectionString, "SELECT count(*) FROM fulfilment.shipments;", cancellationToken));
        Assert.Equal(DeliveredOrderMessages, await MessagesAsync(connectionString, cancellationToken));
    }

    [Fact]
    public async Task StepsAreOffUnlessTurnedOnAndRateLimitedPerSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();

        using (var application = CreateApplication(connectionString))
        using (var client = application.CreateClient())
        {
            var alice = await StartSessionAsync(client, cancellationToken);
            var orderId = await PlaceAsync(client, alice, cancellationToken);
            await ConfirmAsync(connectionString, orderId, cancellationToken);

            Assert.Null(await NextAsync(client, alice, orderId, cancellationToken));
            await TakeAsync(client, alice, orderId, "Pack", HttpStatusCode.NotFound, cancellationToken);
        }

        using (var application = CreateApplication(connectionString, services =>
               {
                   Enable(services);
                   services.PostConfigure<PublicDemoRateLimitOptions>(options => options.DemoOrderStepsPerMinute = 1);
               }))
        using (var client = application.CreateClient())
        {
            var alice = await StartSessionAsync(client, cancellationToken);
            var bob = await StartSessionAsync(client, cancellationToken);

            await TakeAsync(client, alice, Guid.NewGuid(), "Pack", HttpStatusCode.NotFound, cancellationToken);
            await TakeAsync(client, alice, Guid.NewGuid(), "Pack", HttpStatusCode.TooManyRequests, cancellationToken);
            await TakeAsync(client, bob, Guid.NewGuid(), "Pack", HttpStatusCode.NotFound, cancellationToken);
        }
    }

    private const string DeliveredOrderMessages =
        "fulfilment.event.shipment-created.v1,fulfilment.event.shipment-delivered.v1," +
        "fulfilment.event.shipment-dispatched.v1,payments.command.capture.v1";

    private static Task<string> MessagesAsync(string connectionString, CancellationToken cancellationToken) =>
        QueryScalarAsync<string>(
            connectionString,
            "SELECT string_agg(message_type, ',' ORDER BY message_type COLLATE \"C\") FROM fulfilment.outbox_messages;",
            cancellationToken);

    private static void Enable(IServiceCollection services) =>
        services.PostConfigure<DemoOrderStepOptions>(options => options.Enabled = true);

    // Stand-in for the Worker: the order is confirmed and Fulfilment has accepted it.
    private static Task ConfirmAsync(string connectionString, Guid orderId, CancellationToken cancellationToken) =>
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

    // Stand-in for the Worker telling Returns about the delivery, then a real return request.
    private static async Task RequestReturnAsync(
        HttpClient client, string session, string connectionString, Guid orderId, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO returns.return_eligibility (order_id, order_number)
                SELECT id, order_number FROM ordering.orders WHERE id = '{orderId:D}';
            INSERT INTO returns.return_eligibility_lines
                    (order_id, order_line_id, delivered_quantity, authorised_return_quantity, returned_quantity)
                SELECT order_id, id, quantity, 0, 0 FROM ordering.order_lines WHERE order_id = '{orderId:D}';
            INSERT INTO returns.commercial_snapshots (order_id, payment_id, order_number, total_amount, currency, confirmed_at_utc)
                SELECT o.id, gen_random_uuid(), o.order_number, 78.00, 'GBP', now() FROM ordering.orders o WHERE o.id = '{orderId:D}';
            INSERT INTO returns.commercial_snapshot_lines (order_id, order_line_id, quantity, unit_price_amount, currency)
                SELECT order_id, id, quantity, unit_price_amount, currency FROM ordering.order_lines WHERE order_id = '{orderId:D}';
            """,
            cancellationToken);

        var orderLineId = await QueryScalarAsync<Guid>(
            connectionString, $"SELECT id FROM ordering.order_lines WHERE order_id = '{orderId:D}';", cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/customer/orders/{orderId:D}/returns")
        {
            Content = JsonContent.Create(new { requestId = Guid.NewGuid(), lines = new[] { new { orderLineId, quantity = 1 } } })
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> PlaceAsync(HttpClient client, string session, CancellationToken cancellationToken)
    {
        using var response = await PostCheckoutAsync(
            client, session, "move-me", [new { skuCode = "PUMP-001", quantity = 2 }], cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Placed>(cancellationToken))!.OrderId;
    }

    private static async Task TakeAsync(
        HttpClient client, string? session, Guid orderId, string step, HttpStatusCode expected,
        CancellationToken cancellationToken, Guid? requestId = null)
    {
        using var response = await SendAsync(client, session, orderId, step, requestId ?? Guid.NewGuid(), cancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client, string? session, Guid orderId, string step, Guid requestId, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/customer/orders/{orderId:D}/demo-steps")
        {
            Content = JsonContent.Create(new { requestId, step })
        };

        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        }

        return client.SendAsync(request, cancellationToken);
    }

    private static async Task<string?> NextAsync(
        HttpClient client, string session, Guid orderId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/customer/orders/{orderId:D}/timeline");
        request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Timeline>(cancellationToken))!.NextDemoStep;
    }

    private sealed record Placed(Guid OrderId);

    private sealed record Timeline(string? NextDemoStep);
}
