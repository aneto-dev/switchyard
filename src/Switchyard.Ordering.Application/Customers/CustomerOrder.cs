using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Ordering.Application.Customers;

public sealed record CustomerOrderSummary(
    Guid OrderId,
    string OrderNumber,
    OrderStatus Status,
    OrderPlacementState? PlacementState,
    decimal TotalAmount,
    string Currency,
    DateTimeOffset CreatedAtUtc);

// Only what a customer may see: no reservation, payment or provider identifiers.
public sealed record CustomerOrder(
    Guid OrderId,
    string OrderNumber,
    OrderStatus Status,
    OrderPlacementState? PlacementState,
    bool AnyLineRejected,
    PaymentAuthorisationOutcome? PaymentOutcome,
    string? PaymentFailureReason,
    decimal TotalAmount,
    string Currency,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<CustomerOrderLine> Lines);

public sealed record CustomerOrderLine(
    Guid OrderLineId,
    string SkuCode,
    string ProductName,
    int Quantity,
    decimal UnitPriceAmount,
    decimal LineTotalAmount,
    string Currency);
