namespace Switchyard.Catalogue.Infrastructure.Persistence;

internal sealed class ProductRecord
{
    public Guid Id { get; set; }

    public string Slug { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public bool IsPublished { get; set; }

    public List<ProductVariantRecord> Variants { get; } = [];
}

internal sealed class ProductVariantRecord
{
    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public int Position { get; set; }

    public string SkuCode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public decimal UnitPriceAmount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public bool IsActive { get; set; }
}
