namespace Switchyard.Catalogue.Application.Products;

public interface ICatalogueProductQueries
{
    // Published products that have at least one active variant, with only their active variants.
    Task<IReadOnlyList<CatalogueProduct>> ListSellableAsync(CancellationToken cancellationToken);

    // Current sellable price for each requested SKU. SKUs that are unknown, inactive or on an
    // unpublished product are omitted, so callers can tell exactly which ones cannot be sold.
    Task<IReadOnlyList<CatalogueSellableVariant>> GetSellableVariantsAsync(
        IReadOnlyCollection<string> skuCodes, CancellationToken cancellationToken);
}
