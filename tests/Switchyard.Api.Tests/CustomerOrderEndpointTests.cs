using System.Net;
using System.Net.Http.Json;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

public sealed class CustomerOrderEndpointTests
{
    [Fact]
    public async Task SessionsSeeOnlyTheirOwnOrders()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var bob = await StartSessionAsync(client, cancellationToken);

        var aliceFirst = await PlaceAsync(client, alice, "alice-1", "HELMET-001", cancellationToken);
        var aliceSecond = await PlaceAsync(client, alice, "alice-2", "PUMP-001", cancellationToken);
        var bobOrder = await PlaceAsync(client, bob, "bob-1", "LIGHT-001", cancellationToken);

        var aliceOrders = await GetAsync<OrderSummary[]>(client, alice, "/api/customer/orders", cancellationToken);
        var bobOrders = await GetAsync<OrderSummary[]>(client, bob, "/api/customer/orders", cancellationToken);

        Assert.Equal([aliceSecond, aliceFirst], aliceOrders.Select(order => order.OrderId));
        Assert.All(aliceOrders, order => Assert.Equal("Processing", order.State));
        Assert.Equal([bobOrder], bobOrders.Select(order => order.OrderId));

        var own = await GetAsync<OrderView>(client, alice, $"/api/customer/orders/{aliceFirst:D}", cancellationToken);
        Assert.Equal("Helmet (Medium)", Assert.Single(own.Lines).ProductName);

        // The timeline follows the same ownership rule and exposes nothing beyond the steps.
        using var timeline = await SendAsync(client, alice, $"/api/customer/orders/{aliceFirst:D}/timeline", cancellationToken);
        using var foreignTimeline = await SendAsync(client, bob, $"/api/customer/orders/{aliceFirst:D}/timeline", cancellationToken);
        Assert.Matches(
            """^\{"steps":\[\{"step":"OrderPlaced","status":"Done","occurredAtUtc":"[^"]+"\},\{"step":"StockReserved","status":"InProgress","occurredAtUtc":null\}\],"nextDemoStep":null\}$""",
            await timeline.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, foreignTimeline.StatusCode);

        // Another session's order looks exactly like one that does not exist.
        using var foreign = await SendAsync(client, bob, $"/api/customer/orders/{aliceFirst:D}", cancellationToken);
        using var missing = await SendAsync(client, bob, $"/api/customer/orders/{Guid.NewGuid():D}", cancellationToken);
        using var anonymous = await SendAsync(client, token: null, "/api/customer/orders", cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(
            await missing.Content.ReadAsStringAsync(cancellationToken),
            await foreign.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task OrderViewExplainsFailuresAndFollowsDelivery()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(postgres.GetConnectionString());
        using var client = application.CreateClient();
        var session = await StartSessionAsync(client, cancellationToken);

        var failed = await PlaceAsync(client, session, "failed", "BIKE-001-58", cancellationToken);
        var delivered = await PlaceAsync(client, session, "delivered", "PUMP-001", cancellationToken);

        // Stand-ins for what the Worker would record: one order rejected for stock, one shipped and delivered.
        await ExecuteAsync(
            postgres.GetConnectionString(),
            $"""
            UPDATE ordering.orders SET status = 2 WHERE id = '{failed:D}';
            UPDATE ordering.order_placement_processes SET state = 7 WHERE order_id = '{failed:D}';
            UPDATE ordering.order_placement_lines SET state = 2 WHERE order_id = '{failed:D}';

            UPDATE ordering.orders SET status = 1 WHERE id = '{delivered:D}';
            UPDATE ordering.order_placement_processes SET state = 5 WHERE order_id = '{delivered:D}';
            INSERT INTO fulfilment.requests (order_id, order_number, status, confirmed_at_utc, payment_id)
                SELECT id, order_number, 2, now(), gen_random_uuid() FROM ordering.orders WHERE id = '{delivered:D}';
            INSERT INTO fulfilment.request_lines
                    (order_id, order_line_id, position, sku_code, product_name, quantity, prepared_quantity, cancelled_quantity)
                SELECT order_id, id, position, sku_code, product_name, quantity, quantity, 0
                FROM ordering.order_lines WHERE order_id = '{delivered:D}';
            INSERT INTO fulfilment.units VALUES ('{delivered:D}', '00000000-0000-4000-8000-0000000000a1', now());
            INSERT INTO fulfilment.unit_lines
                SELECT '{delivered:D}', '00000000-0000-4000-8000-0000000000a1', id, quantity
                FROM ordering.order_lines WHERE order_id = '{delivered:D}';
            INSERT INTO fulfilment.shipments VALUES
                ('{delivered:D}', '00000000-0000-4000-8000-0000000000b1', now(), now() + interval '1 hour', now() + interval '1 day');
            INSERT INTO fulfilment.shipment_units VALUES
                ('{delivered:D}', '00000000-0000-4000-8000-0000000000b1', '00000000-0000-4000-8000-0000000000a1');
            """,
            cancellationToken);

        var failedView = await GetAsync<OrderView>(client, session, $"/api/customer/orders/{failed:D}", cancellationToken);
        var deliveredView = await GetAsync<OrderView>(client, session, $"/api/customer/orders/{delivered:D}", cancellationToken);

        Assert.Equal("NotCompleted", failedView.State);
        Assert.Equal("OutOfStock", failedView.Problem);
        Assert.Empty(failedView.Shipments);

        Assert.Equal("Delivered", deliveredView.State);
        Assert.Null(deliveredView.Problem);
        var shipment = Assert.Single(deliveredView.Shipments);
        Assert.Equal(1, shipment.ItemQuantity);
        Assert.NotNull(shipment.DeliveredAtUtc);

        // The list stays coarse: it does not load the detail needed to explain a failure.
        var list = await GetAsync<OrderSummary[]>(client, session, "/api/customer/orders", cancellationToken);
        Assert.Equal("NotCompleted", Assert.Single(list, order => order.OrderId == failed).State);
    }

    private static async Task<Guid> PlaceAsync(
        HttpClient client, string session, string key, string skuCode, CancellationToken cancellationToken)
    {
        using var response = await PostCheckoutAsync(
            client, session, key, [new { skuCode, quantity = 1 }], cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Placed>(cancellationToken))!.OrderId;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string? token, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {token}");
        }

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string token, string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, token, path, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<T>(cancellationToken))!;
    }

    private sealed record Placed(Guid OrderId);

    private sealed record OrderSummary(Guid OrderId, string OrderNumber, string State);

    private sealed record OrderView(
        Guid OrderId, string State, string? Problem, IReadOnlyList<Line> Lines, IReadOnlyList<Shipment> Shipments);

    private sealed record Line(string ProductName, int Quantity);

    private sealed record Shipment(int ItemQuantity, DateTimeOffset? DispatchedAtUtc, DateTimeOffset? DeliveredAtUtc);
}
