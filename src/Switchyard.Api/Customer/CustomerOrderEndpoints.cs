using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Api.Access;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Ordering.Application.Customers;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Api.Customer;

// The list explains no failures: the reason needs the order's detail, so it is shown there.
public sealed record CustomerOrderSummaryResponse(
    Guid OrderId, string OrderNumber, string State, decimal TotalAmount, string Currency, DateTimeOffset CreatedAtUtc);

public sealed record CustomerOrderResponse(
    Guid OrderId, string OrderNumber, string State, string? Problem, decimal TotalAmount, string Currency,
    DateTimeOffset CreatedAtUtc, IReadOnlyList<CustomerOrderLineResponse> Lines,
    IReadOnlyList<CustomerShipmentResponse> Shipments);

public sealed record CustomerOrderLineResponse(
    string SkuCode, string ProductName, int Quantity, decimal UnitPriceAmount, decimal LineTotalAmount, string Currency);

public sealed record CustomerShipmentResponse(int ItemQuantity, DateTimeOffset? DispatchedAtUtc, DateTimeOffset? DeliveredAtUtc);

public static class CustomerOrderEndpoints
{
    private const int MaxListedOrders = 50;

    public static IEndpointRouteBuilder MapCustomerOrderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("/api/customer/orders")
                             .WithTags("Customer")
                             .RequireAuthorization();

        group.MapGet(string.Empty, ListAsync).WithName("ListCustomerOrders");
        group.MapGet("/{orderId:guid}", GetAsync).WithName("GetCustomerOrder");

        return endpoints;
    }

    private static async Task<Ok<CustomerOrderSummaryResponse[]>> ListAsync(
        ClaimsPrincipal user, ICustomerOrderQueries orders, CancellationToken cancellationToken)
    {
        var summaries = await orders.ListAsync(OwnerOf(user), MaxListedOrders, cancellationToken);

        // The list skips Fulfilment, so a confirmed order shows as Confirmed until it is opened.
        return TypedResults.Ok(summaries.Select(order => new CustomerOrderSummaryResponse(
                                            order.OrderId,
                                            order.OrderNumber,
                                            CustomerOrderStatus.Describe(
                                                order.Status, order.PlacementState, anyLineRejected: false,
                                                paymentFailureReason: null, shipments: []).State.ToString(),
                                            order.TotalAmount,
                                            order.Currency,
                                            order.CreatedAtUtc))
                                        .ToArray());
    }

    private static async Task<Results<Ok<CustomerOrderResponse>, NotFound>> GetAsync(
        Guid orderId, ClaimsPrincipal user, ICustomerOrderQueries orders, IOperationsFulfilmentQueries fulfilment,
        CancellationToken cancellationToken)
    {
        // Not owned and not found look the same, so order IDs reveal nothing (ADR-0004).
        var order = await orders.GetAsync(OwnerOf(user), orderId, cancellationToken);

        if (order is null)
        {
            return TypedResults.NotFound();
        }

        var shipments = order.Status == OrderStatus.Confirmed
            ? (await fulfilment.GetByOrderIdAsync(orderId, cancellationToken))?.Shipments ?? []
            : [];

        var (state, problem) = CustomerOrderStatus.Describe(
            order.Status,
            order.PlacementState,
            order.AnyLineRejected,
            order.PaymentFailureReason,
            shipments.Select(shipment => new ShipmentProgress(
                         shipment.DispatchedAtUtc is not null, shipment.DeliveredAtUtc is not null))
                     .ToArray());

        return TypedResults.Ok(new CustomerOrderResponse(
            order.OrderId,
            order.OrderNumber,
            state.ToString(),
            problem?.ToString(),
            order.TotalAmount,
            order.Currency,
            order.CreatedAtUtc,
            order.Lines.Select(line => new CustomerOrderLineResponse(
                            line.SkuCode, line.ProductName, line.Quantity, line.UnitPriceAmount,
                            line.LineTotalAmount, line.Currency))
                       .ToArray(),
            shipments.Select(shipment => new CustomerShipmentResponse(
                         shipment.ItemQuantity, shipment.DispatchedAtUtc, shipment.DeliveredAtUtc))
                     .ToArray()));
    }

    private static OrderOwner OwnerOf(ClaimsPrincipal user) =>
        new(user.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
            ?? throw new InvalidOperationException("Customer endpoints require an authenticated owner."));
}
