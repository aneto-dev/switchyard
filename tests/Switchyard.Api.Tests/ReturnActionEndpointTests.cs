using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Switchyard.Api.Access;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Operations;
using Switchyard.Api.Ordering;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Returns.Infrastructure.Persistence;
using static Switchyard.Api.Tests.CheckoutEndpointTests;

namespace Switchyard.Api.Tests;

public sealed class ReturnActionEndpointTests
{
    [Fact]
    public async Task OperatorAuthorisesAndReceivesAReturn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await MigrateReturnsAsync(connectionString, cancellationToken);

        var orderId = Guid.NewGuid();
        var pumpLine = Guid.NewGuid();
        var filterLine = Guid.NewGuid();

        // Stand-in for the Worker: Returns has seen the delivery and the order's commercial snapshot.
        await ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO returns.return_eligibility (order_id, order_number) VALUES ('{orderId:D}', 'SW-00100200');
            INSERT INTO returns.return_eligibility_lines
                (order_id, order_line_id, delivered_quantity, authorised_return_quantity, returned_quantity)
            VALUES ('{orderId:D}', '{pumpLine:D}', 2, 0, 0), ('{orderId:D}', '{filterLine:D}', 1, 0, 0);
            INSERT INTO returns.commercial_snapshots
                (order_id, payment_id, order_number, total_amount, currency, confirmed_at_utc)
            VALUES ('{orderId:D}', gen_random_uuid(), 'SW-00100200', 55.00, 'GBP', now());
            INSERT INTO returns.commercial_snapshot_lines (order_id, order_line_id, quantity, unit_price_amount, currency)
            VALUES ('{orderId:D}', '{pumpLine:D}', 2, 12.50, 'GBP'), ('{orderId:D}', '{filterLine:D}', 1, 30.00, 'GBP');
            """,
            cancellationToken);

        using var application = CreateDevelopmentApplication(connectionString);
        using var client = application.CreateClient();

        var basePath = $"/api/operations/orders/{orderId:D}/returns";
        var initial = await ReadReturnsAsync(client, orderId, cancellationToken);

        Assert.Equal(2, Authorise(initial, pumpLine).Quantity);
        Assert.True(Authorise(initial, filterLine).Enabled);
        Assert.DoesNotContain(initial.Actions, action => action.Kind == "Receive");

        // Authorise, replay the same click, then attempts beyond what is returnable.
        var requestId = Guid.NewGuid();
        Assert.False((await AuthoriseAsync(client, basePath, requestId, pumpLine, 2, HttpStatusCode.OK, cancellationToken))!.Replayed);
        Assert.True((await AuthoriseAsync(client, basePath, requestId, pumpLine, 2, HttpStatusCode.OK, cancellationToken))!.Replayed);
        await AuthoriseAsync(client, basePath, Guid.NewGuid(), pumpLine, 1, HttpStatusCode.Conflict, cancellationToken);
        await AuthoriseAsync(client, basePath, Guid.NewGuid(), filterLine, 2, HttpStatusCode.Conflict, cancellationToken);
        await AuthoriseAsync(client, basePath, Guid.NewGuid(), Guid.NewGuid(), 1, HttpStatusCode.NotFound, cancellationToken);
        await AuthoriseAsync(client, basePath, Guid.NewGuid(), filterLine, 0, HttpStatusCode.BadRequest, cancellationToken);

        var authorised = await ReadReturnsAsync(client, orderId, cancellationToken);
        var request = Assert.Single(authorised.Requests);
        Assert.Equal("Authorised", request.Status);
        Assert.Equal(new RequestLine(pumpLine, 2, 0), Assert.Single(request.Lines));
        Assert.Equal(
            "Every delivered item is already returned or awaiting return.",
            Authorise(authorised, pumpLine).DisabledReason);
        Assert.Equal(2, Receive(authorised, requestId).Quantity);

        // Receiving values the items and requests the refund, caused by the receipt.
        var receiptsPath = $"{basePath}/requests/{requestId:D}/receipts";
        var receiptId = Guid.NewGuid();
        Assert.False((await ActAsync(client, receiptsPath, receiptId, HttpStatusCode.OK, cancellationToken))!.Replayed);
        Assert.True((await ActAsync(client, receiptsPath, receiptId, HttpStatusCode.OK, cancellationToken))!.Replayed);
        await ActAsync(client, receiptsPath, Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);

        Assert.Equal(
            1L,
            await QueryScalarAsync<long>(
                connectionString,
                $"SELECT count(*) FROM returns.outbox_messages WHERE message_type = '{RefundPaymentV1.MessageType}' AND causation_id = '{receiptId:D}';",
                cancellationToken));

        var received = await ReadReturnsAsync(client, orderId, cancellationToken);
        request = Assert.Single(received.Requests);
        Assert.Equal("Received", request.Status);
        var receipt = Assert.Single(request.Receipts);
        Assert.Equal(25.00m, receipt.Refund!.Amount);
        Assert.Equal("Pending", receipt.Refund.Status);
        Assert.Equal("Already received in full.", Receive(received, requestId).DisabledReason);
        Assert.Equal(2, Assert.Single(received.Lines, line => line.OrderLineId == pumpLine).ReturnedQuantity);
        Assert.True(Authorise(received, filterLine).Enabled);

        // Unknown orders and requests, and a missing action ID, are rejected without side effects.
        await ActAsync(client, $"/api/operations/orders/{Guid.NewGuid():D}/returns/requests/{requestId:D}/receipts", Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
        await ActAsync(client, $"{basePath}/requests/{Guid.NewGuid():D}/receipts", Guid.NewGuid(), HttpStatusCode.NotFound, cancellationToken);
        await ActAsync(client, receiptsPath, Guid.Empty, HttpStatusCode.BadRequest, cancellationToken);
    }

    [Fact]
    public async Task ReceivingWaitsForTheCommercialSnapshot()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var postgres = await StartSeededPostgresAsync(cancellationToken);
        var connectionString = postgres.GetConnectionString();
        await MigrateReturnsAsync(connectionString, cancellationToken);

        var orderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();

        await ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO returns.return_eligibility (order_id, order_number) VALUES ('{orderId:D}', 'SW-00100201');
            INSERT INTO returns.return_eligibility_lines
                (order_id, order_line_id, delivered_quantity, authorised_return_quantity, returned_quantity)
            VALUES ('{orderId:D}', '{lineId:D}', 1, 0, 0);
            """,
            cancellationToken);

        using var application = CreateDevelopmentApplication(connectionString);
        using var client = application.CreateClient();

        var basePath = $"/api/operations/orders/{orderId:D}/returns";
        var requestId = Guid.NewGuid();
        await AuthoriseAsync(client, basePath, requestId, lineId, 1, HttpStatusCode.OK, cancellationToken);

        // The receipt is rejected and nothing is recorded until Returns has priced the order.
        await ActAsync(client, $"{basePath}/requests/{requestId:D}/receipts", Guid.NewGuid(), HttpStatusCode.Conflict, cancellationToken);

        Assert.Equal(
            0L,
            await QueryScalarAsync<long>(connectionString, "SELECT count(*) FROM returns.return_receipts;", cancellationToken));
    }

    [Fact]
    public async Task ReturnActionsAreNotExposedOutsideDevelopment()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var application = CreateApplication("Host=localhost;Port=1;Database=unused;Username=unused;Password=unused");
        using var client = application.CreateClient();

        using var response = await client.PostAsJsonAsync(
            $"/api/operations/orders/{Guid.NewGuid():D}/returns/requests",
            new { actionId = Guid.NewGuid(), orderLineId = Guid.NewGuid(), quantity = 1 },
            cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task MigrateReturnsAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var returns = new ReturnsDbContext(
            new DbContextOptionsBuilder<ReturnsDbContext>().UseNpgsql(connectionString).Options);

        await returns.Database.MigrateAsync(cancellationToken);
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

    private static async Task<ActionResult?> AuthoriseAsync(
        HttpClient client, string basePath, Guid actionId, Guid orderLineId, int quantity, HttpStatusCode expected,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            $"{basePath}/requests", new { actionId, orderLineId, quantity }, cancellationToken);

        Assert.Equal(expected, response.StatusCode);

        return expected == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<ActionResult>(cancellationToken)
            : null;
    }

    private static async Task<ActionResult?> ActAsync(
        HttpClient client, string path, Guid actionId, HttpStatusCode expected, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(path, new { actionId }, cancellationToken);

        Assert.Equal(expected, response.StatusCode);

        return expected == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<ActionResult>(cancellationToken)
            : null;
    }

    private static async Task<ReturnsView> ReadReturnsAsync(HttpClient client, Guid orderId, CancellationToken cancellationToken) =>
        (await client.GetFromJsonAsync<ReturnsView>($"/api/operations/orders/{orderId:D}/returns", cancellationToken))!;

    private static ReturnAction Authorise(ReturnsView view, Guid orderLineId) =>
        Assert.Single(view.Actions, action => action.Kind == "Authorise" && action.OrderLineId == orderLineId);

    private static ReturnAction Receive(ReturnsView view, Guid returnRequestId) =>
        Assert.Single(view.Actions, action => action.Kind == "Receive" && action.ReturnRequestId == returnRequestId);

    private sealed record ActionResult(bool Replayed);

    private sealed record ReturnsView(
        Guid OrderId, IReadOnlyList<ReturnLine> Lines, IReadOnlyList<ReturnRequest> Requests, IReadOnlyList<ReturnAction> Actions);

    private sealed record ReturnLine(Guid OrderLineId, int DeliveredQuantity, int AuthorisedReturnQuantity, int ReturnedQuantity);

    private sealed record ReturnRequest(
        Guid ReturnRequestId, string Status, int Quantity, IReadOnlyList<Receipt> Receipts, IReadOnlyList<RequestLine> Lines);

    private sealed record RequestLine(Guid OrderLineId, int Quantity, int ReceivedQuantity);

    private sealed record Receipt(Guid ReturnReceiptId, int Quantity, Refund? Refund);

    private sealed record Refund(string Status, decimal Amount, string Currency);

    private sealed record ReturnAction(
        string Kind, Guid? OrderLineId, Guid? ReturnRequestId, int Quantity, bool Enabled, string? DisabledReason);
}
