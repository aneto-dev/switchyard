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

public sealed record CatalogueSellableVariant(
    string SkuCode,
    string ProductName,
    string VariantName,
    bool ProductHasOptions,
    decimal UnitPriceAmount,
    string Currency);
