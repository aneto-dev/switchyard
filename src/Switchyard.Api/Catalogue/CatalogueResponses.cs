namespace Switchyard.Api.Catalogue;

public sealed record CatalogueProductResponse(
    Guid ProductId,
    string Slug,
    string Name,
    string Description,
    IReadOnlyList<CatalogueVariantResponse> Variants);

public sealed record CatalogueVariantResponse(
    Guid VariantId,
    string SkuCode,
    string Name,
    decimal UnitPriceAmount,
    string Currency);
