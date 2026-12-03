using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Switchyard.Api.Access;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Operations;
using Switchyard.Api.Ordering;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

public sealed class FulfilmentActionEndpointTests
{
    [Fact]
    public async Task OperatorMovesAnOrderFromPreparationToDelivery()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        using var application = CreateDevelopmentApplication(connectionString);
        using var client = application.CreateClient();

        var session = await StartSessionAsync(client, cancellationToken);
        using var placed = await PostCheckoutAsync(
            client, session, "fulfil-me", [new { skuCode = "PUMP-001", quantity = 2 }], cancellationToken);
        var orderId = (await placed.Content.ReadFromJsonAsync<Placed>(cancellationToken))!.OrderId;

        // Stand-in for the Worker: confirm the order and have Fulfilment accept it.
        await ExecuteAsync(
            connectionString,
            $"""
            UPDATE ordering.orders SET status = 1 WHERE id = '{orderId:D}';
            UPDATE ordering.order_placement_processes SET state = 5 WHERE order_id = '{orderId:D}';
            INSERT INTO fulfilment.requests (order_id, order_number, status, confirmed_at_utc, payment_id)
                SELECT id, order_number, 0, now(), gen_random_uuid() FROM ordering.orders WHERE id = '{orderId:D}';
            INSERT INTO fulfilment.request_lines
                    (order_id, order_line_id, position, sku_code, product_name, quantity, prepared_quantity, cancelled_quantity)
                SELECT order_id, id, position, sku_code, product_name, quantity, 0, 0
                FROM ordering.order_lines WHERE order_id = '{orderId:D}';
            """,
            cancellationToken);

        var basePath = $"/api/operations/orders/{orderId:D}/fulfilment";
        var initial = await ReadFulfilmentAsync(client, orderId, cancellationToken);

        Assert.True(Action(initial, "Prepare").Enabled);
        Assert.Equal("No prepared items are waiting to be packed.", Action(initial, "Pack").DisabledReason);
        Assert.Equal("Confirmed", (await ReadCustomerOrderAsync(client, session, orderId, cancellationToken)).State);

        // Prepare, replay the same click, then a genuinely second attempt.
        var prepare = Guid.NewGuid();
        Assert.False((await ActAsync(client, $"{basePath}/prepare", prepare, HttpStatusCode.OK, cancellationToken))!.Replayed);
        Assert.True((await ActAsync(client, $"{basePath}/prepare", prepare, HttpStatusCode.OK, cancellationToken))!.Replayed);
        await ActAsync(client, $"{basePath}/prepare", Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);

        var shipmentId = Guid.NewGuid();
        await ActAsync(client, $"{basePath}/shipments", shipmentId, HttpStatusCode.OK, cancellationToken);
        await ActAsync(client, $"{basePath}/shipments", Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);

        var packed = await ReadFulfilmentAsync(client, orderId, cancellationToken);
        Assert.Equal(2, Assert.Single(packed.Shipments).ItemQuantity);
        Assert.True(Action(packed, "Dispatch", shipmentId).Enabled);
        Assert.Equal("Not dispatched yet.", Action(packed, "Deliver", shipmentId).DisabledReason);

        var shipmentPath = $"{basePath}/shipments/{shipmentId:D}";
        await ActAsync(client, $"{shipmentPath}/deliver", Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);

        var dispatch = Guid.NewGuid();
        await ActAsync(client, $"{shipmentPath}/dispatch", dispatch, HttpStatusCode.OK, cancellationToken);
        Assert.True((await ActAsync(client, $"{shipmentPath}/dispatch", Guid.NewGuid(), HttpStatusCode.OK, cancellationToken))!.Replayed);

        // Dispatch requests payment capture once, caused by the operator's action.
        Assert.Equal(
            1L,
            await QueryScalarAsync<long>(
                connectionString,
                $"SELECT count(*) FROM fulfilment.outbox_messages WHERE message_type = 'payments.command.capture.v1' AND causation_id = '{dispatch:D}';",
                cancellationToken));
        Assert.Equal("Pending", (await ReadFulfilmentAsync(client, orderId, cancellationToken)).Capture.Status);
        Assert.Equal("Shipped", (await ReadCustomerOrderAsync(client, session, orderId, cancellationToken)).State);

        await ActAsync(client, $"{shipmentPath}/deliver", Guid.NewGuid(), HttpStatusCode.OK, cancellationToken);
        Assert.True((await ActAsync(client, $"{shipmentPath}/deliver", Guid.NewGuid(), HttpStatusCode.OK, cancellationToken))!.Replayed);

        Assert.Equal("Delivered", (await ReadCustomerOrderAsync(client, session, orderId, cancellationToken)).State);
        Assert.Equal(
            1L,
            await QueryScalarAsync<long>(
                connectionString,
                "SELECT count(*) FROM fulfilment.outbox_messages WHERE message_type = 'fulfilment.event.shipment-delivered.v1';",
                cancellationToken));
        Assert.All((await ReadFulfilmentAsync(client, orderId, cancellationToken)).Actions, action => Assert.False(action.Enabled));

        // Unknown orders and shipments, and a missing action ID, are rejected without side effects.
        await ActAsync(client, $"/api/operations/orders/{Guid.NewGuid():D}/fulfilment/prepare", Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
        await ActAsync(client, $"{basePath}/shipments/{Guid.NewGuid():D}/dispatch", Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
        await ActAsync(client, $"{basePath}/prepare", Guid.Empty, HttpStatusCode.BadRequest, cancellationToken);
    }

    [Fact]
    public async Task FulfilmentActionsAreNotExposedOutsideDevelopment()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var application = CreateApplication("Host=localhost;Port=1;Database=unused;Username=unused;Password=unused");
        using var client = application.CreateClient();

        using var response = await client.PostAsJsonAsync(
            $"/api/operations/orders/{Guid.NewGuid():D}/fulfilment/prepare", new { actionId = Guid.NewGuid() }, cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateDevelopmentApplication(string connectionString) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.PostConfigure<OrderingDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<CatalogueDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<AccessDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<FulfilmentDatabaseOptions>(options => options.ConnectionString = connectionString);
                    services.PostConfigure<ReturnsDatabaseOptions>(options => options.ConnectionString = connectionString);
                });
            });

    private static async Task<ActionResult?> ActAsync(
        HttpClient client, string path, Guid actionId, HttpStatusCode expected, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(path, new { actionId }, cancellationToken);

        Assert.Equal(expected, response.StatusCode);

        return expected == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<ActionResult>(cancellationToken)
            : null;
    }

    private static async Task<FulfilmentView> ReadFulfilmentAsync(HttpClient client, Guid orderId, CancellationToken cancellationToken) =>
        (await client.GetFromJsonAsync<FulfilmentView>($"/api/operations/orders/{orderId:D}/fulfilment", cancellationToken))!;

    private static async Task<CustomerOrder> ReadCustomerOrderAsync(
        HttpClient client, string session, Guid orderId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/customer/orders/{orderId:D}");
        request.Headers.TryAddWithoutValidation("Authorization", $"DemoSession {session}");
        using var response = await client.SendAsync(request, cancellationToken);

        return (await response.Content.ReadFromJsonAsync<CustomerOrder>(cancellationToken))!;
    }

    private static FulfilmentAction Action(FulfilmentView view, string kind, Guid? shipmentId = null) =>
        Assert.Single(view.Actions, action => action.Kind == kind && action.ShipmentId == shipmentId);

    private sealed record Placed(Guid OrderId);

    private sealed record ActionResult(bool Replayed);

    private sealed record CustomerOrder(string State);

    private sealed record FulfilmentView(
        Capture Capture, IReadOnlyList<Shipment> Shipments, IReadOnlyList<FulfilmentAction> Actions);

    private sealed record Capture(string Status);

    private sealed record Shipment(Guid ShipmentId, int ItemQuantity);

    private sealed record FulfilmentAction(string Kind, Guid? ShipmentId, bool Enabled, string? DisabledReason);
}
