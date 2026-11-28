using Microsoft.EntityFrameworkCore;

namespace Switchyard.Catalogue.Infrastructure.Persistence;

public sealed class CatalogueDbContext : DbContext
{
    public CatalogueDbContext(DbContextOptions<CatalogueDbContext> options)
        : base(options)
    {
    }

    internal DbSet<ProductRecord> Products => Set<ProductRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var product = modelBuilder.Entity<ProductRecord>();
        product.ToTable(
            "products",
            "catalogue",
            table =>
            {
                table.HasCheckConstraint("ck_products_slug", "slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$'");
                table.HasCheckConstraint("ck_products_name_not_blank", "btrim(name) <> ''");
            });
        product.HasKey(record => record.Id).HasName("pk_products");
        product.Property(record => record.Id).HasColumnName("id");
        product.Property(record => record.Slug).HasColumnName("slug").HasMaxLength(100).IsRequired();
        product.Property(record => record.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        product.Property(record => record.Description).HasColumnName("description").HasMaxLength(2000).IsRequired();
        product.Property(record => record.IsPublished).HasColumnName("is_published");
        product.HasIndex(record => record.Slug).IsUnique().HasDatabaseName("ux_products_slug");

        var variant = modelBuilder.Entity<ProductVariantRecord>();
        variant.ToTable(
            "product_variants",
            "catalogue",
            table =>
            {
                table.HasCheckConstraint("ck_product_variants_position", "position >= 0");
                table.HasCheckConstraint("ck_product_variants_sku_not_blank", "btrim(sku_code) <> ''");
                table.HasCheckConstraint("ck_product_variants_name_not_blank", "btrim(name) <> ''");
                table.HasCheckConstraint("ck_product_variants_unit_price", "unit_price_amount > 0");
                table.HasCheckConstraint("ck_product_variants_currency", "currency ~ '^[A-Z]{3}$'");
            });
        variant.HasKey(record => record.Id).HasName("pk_product_variants");
        variant.Property(record => record.Id).HasColumnName("id");
        variant.Property(record => record.ProductId).HasColumnName("product_id");
        variant.Property(record => record.Position).HasColumnName("position");
        variant.Property(record => record.SkuCode).HasColumnName("sku_code").HasMaxLength(100).IsRequired();
        variant.Property(record => record.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
        variant.Property(record => record.UnitPriceAmount).HasColumnName("unit_price_amount").HasColumnType("numeric(12,2)");
        variant.Property(record => record.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        variant.Property(record => record.IsActive).HasColumnName("is_active");
        // SKUs are the identity Ordering and Inventory already use, so they are unique across the catalogue.
        variant.HasIndex(record => record.SkuCode).IsUnique().HasDatabaseName("ux_product_variants_sku_code");
        variant.HasIndex(record => new { record.ProductId, record.Position })
               .IsUnique()
               .HasDatabaseName("ux_product_variants_product_position");

        product.HasMany(record => record.Variants)
               .WithOne()
               .HasForeignKey(record => record.ProductId)
               .HasConstraintName("fk_product_variants_products")
               .OnDelete(DeleteBehavior.Cascade);
    }
}
