namespace Switchyard.Catalogue.Application.Products;

public sealed record CatalogueProduct(
    Guid ProductId,
    string Slug,
    string Name,
    string Description,
    IReadOnlyList<CatalogueVariant> Variants);

public sealed record CatalogueVariant(
    Guid VariantId,
    string SkuCode,
    string Name,
    decimal UnitPriceAmount,
    string Currency);
