using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Switchyard.Api.Access;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

public sealed class CustomerReturnEndpointTests
{
    [Fact]
    public async Task CustomerRequestsAReturnForTheirDeliveredOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        using var application = CreateApplication(connectionString);
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var bob = await StartSessionAsync(client, cancellationToken);
        var orderId = await PlaceAsync(client, alice, cancellationToken);
        var lineId = await QueryScalarAsync<Guid>(
            connectionString, $"SELECT id FROM ordering.order_lines WHERE order_id = '{orderId:D}';", cancellationToken);

        // Nothing has been delivered, so Returns does not know the order yet.
        await RequestAsync(client, alice, orderId, Guid.NewGuid(), [(lineId, 1)], HttpStatusCode.Conflict, cancellationToken);

        // Stand-in for the Worker: the order is confirmed and delivered, and Returns has priced it.
        await ExecuteAsync(
            connectionString,
            $"""
            UPDATE ordering.orders SET status = 1 WHERE id = '{orderId:D}';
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

        var delivered = await GetOrderAsync(client, alice, orderId, cancellationToken);
        Assert.Equal(2, Assert.Single(delivered.Lines).ReturnableQuantity);
        Assert.Empty(delivered.Returns);

        // Request, replay the same form, then ask for more than is left.
        var requestId = Guid.NewGuid();
        Assert.False((await RequestAsync(client, alice, orderId, requestId, [(lineId, 1)], HttpStatusCode.OK, cancellationToken))!.Replayed);
        Assert.True((await RequestAsync(client, alice, orderId, requestId, [(lineId, 1)], HttpStatusCode.OK, cancellationToken))!.Replayed);
        await RequestAsync(client, alice, orderId, Guid.NewGuid(), [(lineId, 2)], HttpStatusCode.Conflict, cancellationToken);

        // Another session cannot see or act on the order, and invalid requests change nothing.
        await RequestAsync(client, bob, orderId, Guid.NewGuid(), [(lineId, 1)], HttpStatusCode.NotFound, cancellationToken);
        await RequestAsync(client, null, orderId, Guid.NewGuid(), [(lineId, 1)], HttpStatusCode.Unauthorized, cancellationToken);
        await RequestAsync(client, alice, orderId, Guid.NewGuid(), [], HttpStatusCode.BadRequest, cancellationToken);
        await RequestAsync(client, alice, orderId, Guid.NewGuid(), [(lineId, 1), (lineId, 1)], HttpStatusCode.BadRequest, cancellationToken);

        var requested = await GetOrderAsync(client, alice, orderId, cancellationToken);
        Assert.Equal(1, Assert.Single(requested.Lines).ReturnableQuantity);
        var pending = Assert.Single(requested.Returns);
        Assert.Equal(new Return(requestId, "Requested", 1, 0m, "GBP"), pending);

        // Stand-in for the operator receiving the item and Payments confirming the refund.
        await ExecuteAsync(
            connectionString,
            $"""
            UPDATE returns.return_requests SET status = 2 WHERE return_request_id = '{requestId:D}';
            UPDATE returns.return_eligibility_lines SET authorised_return_quantity = 0, returned_quantity = 1 WHERE order_id = '{orderId:D}';
            INSERT INTO returns.return_receipts (order_id, return_receipt_id, return_request_id, received_at_utc)
                VALUES ('{orderId:D}', '00000000-0000-4000-8000-0000000000c1', '{requestId:D}', now());
            INSERT INTO returns.return_receipt_lines (order_id, return_receipt_id, order_line_id, quantity)
                VALUES ('{orderId:D}', '00000000-0000-4000-8000-0000000000c1', '{lineId:D}', 1);
            INSERT INTO returns.return_refunds
                    (order_id, return_receipt_id, return_request_id, payment_id, amount, currency, status, provider_reference, requested_at_utc, updated_at_utc)
                VALUES ('{orderId:D}', '00000000-0000-4000-8000-0000000000c1', '{requestId:D}', gen_random_uuid(), 39.00, 'GBP', 2, 'refund-001', now(), now());
            """,
            cancellationToken);

        var refunded = Assert.Single((await GetOrderAsync(client, alice, orderId, cancellationToken)).Returns);
        Assert.Equal(new Return(requestId, "Refunded", 1, 39.00m, "GBP"), refunded);
    }

    [Fact]
    public async Task ReturnRequestsAreRateLimitedPerSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        using var application = CreateApplication(
            postgres.GetConnectionString(),
            services => services.PostConfigure<PublicDemoRateLimitOptions>(options => options.ReturnRequestsPerMinute = 1));
        using var client = application.CreateClient();

        var alice = await StartSessionAsync(client, cancellationToken);
        var bob = await StartSessionAsync(client, cancellationToken);
        var unknownOrder = Guid.NewGuid();
        var line = Guid.NewGuid();

        await RequestAsync(client, alice, unknownOrder, Guid.NewGuid(), [(line, 1)], HttpStatusCode.NotFound, cancellationToken);
        await RequestAsync(client, alice, unknownOrder, Guid.NewGuid(), [(line, 1)], HttpStatusCode.TooManyRequests, cancellationToken);

        // The limit is per session, so another customer is unaffected.
        await RequestAsync(client, bob, unknownOrder, Guid.NewGuid(), [(line, 1)], HttpStatusCode.NotFound, cancellationToken);
    }

    private static async Task<Guid> PlaceAsync(HttpClient client, string session, CancellationToken cancellationToken)
    {
        using var response = await PostCheckoutAsync(
            client, session, "return-me", [new { skuCode = "PUMP-001", quantity = 2 }], cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Placed>(cancellationToken))!.OrderId;
    }

    private static async Task<Requested?> RequestAsync(
        HttpClient client, string? session, Guid orderId, Guid requestId, (Guid OrderLineId, int Quantity)[] lines,
        HttpStatusCode expected, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/customer/orders/{orderId:D}/returns")
        {
            Content = JsonContent.Create(new
            {
                requestId,
                lines = lines.Select(line => new { orderLineId = line.OrderLineId, quantity = line.Quantity })
            })
        };

        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        }

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(expected, response.StatusCode);

        return expected == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<Requested>(cancellationToken)
            : null;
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

    private sealed record Requested(Guid ReturnRequestId, bool Replayed);

    private sealed record OrderView(IReadOnlyList<Line> Lines, IReadOnlyList<Return> Returns);

    private sealed record Line(Guid OrderLineId, int Quantity, int ReturnableQuantity);

    private sealed record Return(Guid ReturnRequestId, string State, int ItemQuantity, decimal RefundAmount, string Currency);
}
