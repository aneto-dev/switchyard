namespace Switchyard.Api.Checkout;

// Customers send only what they want; names and prices come from the catalogue.
public sealed record CheckoutRequest(IReadOnlyList<CheckoutLineRequest?>? Lines);

public sealed record CheckoutLineRequest(string? SkuCode, int Quantity);
