import { addToBasket } from "@/app/actions";
import { maxQuantityPerSku } from "@/lib/basket";
import { formatMoney } from "@/lib/format";
import type { CatalogueProduct } from "@/lib/catalogue-api";

const quantities = Array.from({ length: maxQuantityPerSku }, (_, index) => index + 1);
const fieldClass =
  "rounded-md border border-[var(--border)] bg-black/20 px-3 py-2 text-sm text-[var(--text)]";

export function AddToBasketForm({ product }: { product: CatalogueProduct }) {
  const hasOptions = product.variants.length > 1;

  return (
    <form action={addToBasket} className="mt-4 flex flex-wrap items-end gap-2">
      {hasOptions ? (
        <label className="flex flex-col gap-1 text-xs text-[var(--muted)]">
          Option
          <select name="skuCode" className={fieldClass} defaultValue={product.variants[0].skuCode}>
            {product.variants.map((variant) => (
              <option key={variant.variantId} value={variant.skuCode}>
                {variant.name} · {formatMoney(variant.unitPriceAmount, variant.currency)}
              </option>
            ))}
          </select>
        </label>
      ) : (
        <input type="hidden" name="skuCode" value={product.variants[0].skuCode} />
      )}
      <label className="flex flex-col gap-1 text-xs text-[var(--muted)]">
        Qty
        <select name="quantity" className={fieldClass} defaultValue="1">
          {quantities.map((quantity) => (
            <option key={quantity} value={quantity}>
              {quantity}
            </option>
          ))}
        </select>
      </label>
      <button
        type="submit"
        className="rounded-md bg-sky-400/90 px-4 py-2 text-sm font-medium text-slate-950 hover:bg-sky-300"
      >
        Add to basket
      </button>
    </form>
  );
}
