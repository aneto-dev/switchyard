using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Api.Access;
using Switchyard.Api.Ordering;
using Switchyard.Catalogue.Application.Products;
using Switchyard.Ordering.Application.Orders;

namespace Switchyard.Api.Checkout;

public static class CheckoutEndpoints
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 128;
    private const int MaxLines = 20;

    // Keeps the public demo from placing absurd orders against simulated stock.
    private const int MaxQuantityPerSku = 10;

    public static IEndpointRouteBuilder MapCheckoutEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Every order placed through checkout belongs to the caller's demo session (ADR-0005).
        endpoints.MapPost("/api/checkout", CheckoutAsync)
                 .WithTags("Checkout")
                 .WithName("Checkout")
                 .RequireAuthorization()
                 .RequireRateLimiting(RateLimiting.CheckoutPolicy);

        return endpoints;
    }

    private static async Task<Results<
        Created<CreateOrderResponse>,
        Ok<CreateOrderResponse>,
        Conflict<CreateOrderConflictResponse>,
        ValidationProblem>> CheckoutAsync(
        CheckoutRequest request, ICatalogueProductQueries catalogue, CreatePendingOrderHandler handler,
        LinkGenerator linkGenerator, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var owner = httpContext.User.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
                    ?? throw new InvalidOperationException("Checkout requires an authenticated owner.");

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var keys = httpContext.Request.Headers[IdempotencyKeyHeader];
        var idempotencyKey = keys.Count == 1 ? keys[0]?.Trim() : null;

        if (string.IsNullOrEmpty(idempotencyKey))
        {
            errors["idempotencyKey"] = ["Exactly one Idempotency-Key header is required."];
        }
        else if (idempotencyKey.Length > MaxIdempotencyKeyLength)
        {
            errors["idempotencyKey"] = [$"Idempotency-Key cannot exceed {MaxIdempotencyKeyLength} characters."];
        }

        var requested = MergeLines(request, errors);

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var variants = (await catalogue.GetSellableVariantsAsync(
                           requested.Select(line => line.SkuCode).ToArray(), cancellationToken))
            .ToDictionary(variant => variant.SkuCode, StringComparer.Ordinal);

        var lines = new List<CreatePendingOrderLine>();

        foreach (var line in requested)
        {
            if (!variants.TryGetValue(line.SkuCode, out var variant))
            {
                errors[$"lines[{line.FirstIndex}].skuCode"] = [$"'{line.SkuCode}' is not available."];
                continue;
            }

            lines.Add(new CreatePendingOrderLine(
                variant.SkuCode,
                variant.ProductHasOptions ? $"{variant.ProductName} ({variant.VariantName})" : variant.ProductName,
                line.Quantity,
                variant.UnitPriceAmount,
                variant.Currency));
        }

        if (errors.Count == 0 && lines.Select(line => line.Currency).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            errors["lines"] = ["Items priced in different currencies cannot be checked out together."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        CreatePendingOrderResult result;

        try
        {
            result = await handler.HandleAsync(
                new CreatePendingOrderCommand(idempotencyKey!, lines, owner), cancellationToken);
        }
        catch (OrderRequestConflictException exception)
        {
            // Also reached when a retry with the same key arrives after a catalogue price change,
            // because the original order was accepted at the old price, and when another session
            // reuses this key, which must never replay someone else's order.
            return TypedResults.Conflict(new CreateOrderConflictResponse(exception.Message));
        }

        var location = linkGenerator.GetPathByName("GetCustomerOrder", new { orderId = result.OrderId })
                       ?? throw new InvalidOperationException("Could not generate the created order location.");

        var response = new CreateOrderResponse(
            result.OrderId, result.OrderNumber, result.Status, result.TotalAmount, result.Currency, result.CreatedAtUtc);

        if (result.Replayed)
        {
            httpContext.Response.Headers.Location = location;
            return TypedResults.Ok(response);
        }

        return TypedResults.Created(location, response);
    }

    // Merges repeated SKUs, keeping first-seen order so errors point at the customer's own line.
    private static List<RequestedLine> MergeLines(CheckoutRequest request, Dictionary<string, string[]> errors)
    {
        var merged = new List<RequestedLine>();

        if (request.Lines is null || request.Lines.Count == 0)
        {
            errors["lines"] = ["At least one line is required."];
            return merged;
        }

        if (request.Lines.Count > MaxLines)
        {
            errors["lines"] = [$"A checkout cannot contain more than {MaxLines} lines."];
            return merged;
        }

        for (var index = 0; index < request.Lines.Count; index++)
        {
            var line = request.Lines[index];

            if (line is null || string.IsNullOrWhiteSpace(line.SkuCode))
            {
                errors[$"lines[{index}].skuCode"] = ["SKU code is required."];
                continue;
            }

            if (line.Quantity is < 1 or > MaxQuantityPerSku)
            {
                errors[$"lines[{index}].quantity"] = [$"Quantity must be between 1 and {MaxQuantityPerSku}."];
                continue;
            }

            var skuCode = line.SkuCode.Trim();
            var existing = merged.FindIndex(candidate => candidate.SkuCode == skuCode);

            if (existing < 0)
            {
                merged.Add(new RequestedLine(skuCode, line.Quantity, index));
                continue;
            }

            var quantity = merged[existing].Quantity + line.Quantity;

            if (quantity > MaxQuantityPerSku)
            {
                errors[$"lines[{index}].quantity"] = [$"Quantity for '{skuCode}' cannot exceed {MaxQuantityPerSku}."];
                continue;
            }

            merged[existing] = merged[existing] with { Quantity = quantity };
        }

        return merged;
    }

    private sealed record RequestedLine(string SkuCode, int Quantity, int FirstIndex);
}
