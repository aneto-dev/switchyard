import { CatalogueApiError, listProducts, type CatalogueProduct } from "@/lib/catalogue-api";
import { formatMoney } from "@/lib/format";

function priceLabel(product: CatalogueProduct): string {
  const prices = product.variants.map((variant) => variant.unitPriceAmount);
  const lowest = Math.min(...prices);
  const currency = product.variants[0].currency;
  const label = formatMoney(lowest, currency);

  return prices.some((price) => price !== lowest) ? `From ${label}` : label;
}

export default async function ShopPage() {
  let products: CatalogueProduct[] = [];
  let error: string | null = null;

  try {
    products = await listProducts();
  } catch (exception) {
    if (!(exception instanceof CatalogueApiError)) {
      throw exception;
    }

    error = exception.message;
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">Shop</h1>
        <p className="mt-1 text-sm text-[var(--muted)]">Bikes, kit and accessories.</p>
      </div>

      {error ? (
        <p role="alert" className="rounded-md border border-rose-400/40 bg-rose-400/10 px-4 py-3 text-sm text-rose-100">
          {error}
        </p>
      ) : products.length === 0 ? (
        <p className="rounded-md border border-[var(--border)] px-4 py-6 text-sm text-[var(--muted)]">
          No products are available yet.
        </p>
      ) : (
        <ul className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {products.map((product) => (
            <li
              key={product.productId}
              className="flex flex-col rounded-lg border border-[var(--border)] bg-[color:var(--surface)]/60 p-5"
            >
              <h2 className="text-lg font-semibold">{product.name}</h2>
              <p className="mt-1 text-sm font-medium text-[var(--accent)]">{priceLabel(product)}</p>
              <p className="mt-3 flex-1 text-sm leading-6 text-[var(--muted)]">{product.description}</p>
              {product.variants.length > 1 ? (
                <ul className="mt-4 flex flex-wrap gap-2" aria-label={`${product.name} options`}>
                  {product.variants.map((variant) => (
                    <li
                      key={variant.variantId}
                      className="rounded-full border border-[var(--border)] px-3 py-1 text-xs text-[var(--muted)]"
                    >
                      {variant.name}
                    </li>
                  ))}
                </ul>
              ) : null}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
