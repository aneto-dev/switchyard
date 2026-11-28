using Microsoft.EntityFrameworkCore;
using Switchyard.Catalogue.Application.Products;

namespace Switchyard.Catalogue.Infrastructure.Persistence;

public sealed class EfCatalogueProductQueries : ICatalogueProductQueries
{
    private readonly CatalogueDbContext _dbContext;

    public EfCatalogueProductQueries(CatalogueDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<IReadOnlyList<CatalogueProduct>> ListSellableAsync(CancellationToken cancellationToken)
    {
        var products = await _dbContext.Products
            .AsNoTracking()
            .Where(product => product.IsPublished && product.Variants.Any(variant => variant.IsActive))
            .OrderBy(product => product.Name)
            .ThenBy(product => product.Id)
            .Select(product => new CatalogueProduct(
                product.Id,
                product.Slug,
                product.Name,
                product.Description,
                product.Variants
                    .Where(variant => variant.IsActive)
                    .OrderBy(variant => variant.Position)
                    .Select(variant => new CatalogueVariant(
                        variant.Id,
                        variant.SkuCode,
                        variant.Name,
                        variant.UnitPriceAmount,
                        variant.Currency))
                    .ToList()))
            .ToListAsync(cancellationToken);

        return products;
    }

    public async Task<IReadOnlyList<CatalogueSellableVariant>> GetSellableVariantsAsync(
        IReadOnlyCollection<string> skuCodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skuCodes);

        if (skuCodes.Count == 0)
        {
            return [];
        }

        var requested = skuCodes.Distinct(StringComparer.Ordinal).ToArray();

        return await _dbContext.Products
            .AsNoTracking()
            .Where(product => product.IsPublished)
            .SelectMany(
                product => product.Variants.Where(variant => variant.IsActive && requested.Contains(variant.SkuCode)),
                (product, variant) => new CatalogueSellableVariant(
                    variant.SkuCode,
                    product.Name,
                    variant.Name,
                    product.Variants.Count(candidate => candidate.IsActive) > 1,
                    variant.UnitPriceAmount,
                    variant.Currency))
            .ToListAsync(cancellationToken);
    }
}
