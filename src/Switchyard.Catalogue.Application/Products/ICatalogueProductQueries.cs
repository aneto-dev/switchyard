namespace Switchyard.Catalogue.Application.Products;

public interface ICatalogueProductQueries
{
    // Published products that have at least one active variant, with only their active variants.
    Task<IReadOnlyList<CatalogueProduct>> ListSellableAsync(CancellationToken cancellationToken);
}
