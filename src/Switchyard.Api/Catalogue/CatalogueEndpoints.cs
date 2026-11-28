using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Catalogue.Application.Products;

namespace Switchyard.Api.Catalogue;

public static class CatalogueEndpoints
{
    public static IEndpointRouteBuilder MapCatalogueEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Browsing needs no identity, so unlike the operations endpoints these are public.
        endpoints.MapGroup("/api/catalogue")
                 .WithTags("Catalogue")
                 .MapGet("/products", ListProductsAsync)
                 .WithName("ListCatalogueProducts");

        return endpoints;
    }

    private static async Task<Ok<CatalogueProductResponse[]>> ListProductsAsync(
        ICatalogueProductQueries queries, CancellationToken cancellationToken)
    {
        var products = await queries.ListSellableAsync(cancellationToken);

        var response = products.Select(product => new CatalogueProductResponse(
                                   product.ProductId,
                                   product.Slug,
                                   product.Name,
                                   product.Description,
                                   product.Variants.Select(variant => new CatalogueVariantResponse(
                                                       variant.VariantId,
                                                       variant.SkuCode,
                                                       variant.Name,
                                                       variant.UnitPriceAmount,
                                                       variant.Currency))
                                                   .ToArray()))
                               .ToArray();

        return TypedResults.Ok(response);
    }
}
