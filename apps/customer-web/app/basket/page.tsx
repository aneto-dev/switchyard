import type { Metadata } from "next";
import Link from "next/link";
import { placeOrder, removeFromBasket, updateQuantity } from "@/app/actions";
import { maxQuantityPerSku, readBasket } from "@/lib/basket";
import { CatalogueApiError, listProducts, type CatalogueVariant } from "@/lib/catalogue-api";
import { formatMoney } from "@/lib/format";

export const metadata: Metadata = { title: "Basket" };

type SearchParams = Promise<Record<string, string | string[] | undefined>>;

const notices: Record<string, string> = {
  "prices-changed": "Some prices changed since you last checked out. Please review your basket and place the order again.",
  rejected: "Some items in your basket can't be ordered right now. Remove them and try again.",
};

const quantities = Array.from({ length: maxQuantityPerSku }, (_, index) => index + 1);
const buttonClass = "rounded-md border border-[var(--border)] px-3 py-1.5 text-xs hover:bg-white/5";

export default async function BasketPage({ searchParams }: { searchParams: SearchParams }) {
  const { notice } = await searchParams;
  const noticeText = typeof notice === "string" ? notices[notice] : undefined;
  const basket = await readBasket();

  if (basket.lines.length === 0) {
    return (
      <div className="space-y-4">
        <h1 className="text-2xl font-semibold tracking-tight">Basket</h1>
        <p className="text-sm text-[var(--muted)]">Your basket is empty.</p>
        <Link href="/" className="text-sm text-[var(--accent)] underline-offset-4 hover:underline">
          Continue shopping
        </Link>
      </div>
    );
  }

  let catalogueError: string | null = null;
  const variants = new Map<string, { productName: string; variant: CatalogueVariant; hasOptions: boolean }>();

  try {
    for (const product of await listProducts()) {
      for (const variant of product.variants) {
        variants.set(variant.skuCode, {
          productName: product.name,
          variant,
          hasOptions: product.variants.length > 1,
        });
      }
    }
  } catch (exception) {
    if (!(exception instanceof CatalogueApiError)) {
      throw exception;
    }

    catalogueError = exception.message;
  }

  const lines = basket.lines.map((line) => ({ ...line, item: variants.get(line.skuCode) }));
  const priced = lines.filter((line) => line.item);
  const currency = priced[0]?.item?.variant.currency ?? "GBP";
  // Shown for review only; the order total is calculated by the API from catalogue prices.
  const total = priced.reduce((sum, line) => sum + line.quantity * line.item!.variant.unitPriceAmount, 0);
  const canCheckout = !catalogueError && priced.length === lines.length;

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">Basket</h1>

      {noticeText ? (
        <p role="status" className="rounded-md border border-amber-400/40 bg-amber-400/10 px-4 py-3 text-sm text-amber-100">
          {noticeText}
        </p>
      ) : null}

      {catalogueError ? (
        <p role="alert" className="rounded-md border border-rose-400/40 bg-rose-400/10 px-4 py-3 text-sm text-rose-100">
          {catalogueError}
        </p>
      ) : null}

      <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)]">
        {lines.map((line) => (
          <li key={line.skuCode} className="flex flex-wrap items-center gap-4 px-4 py-4">
            <div className="min-w-48 flex-1">
              {line.item ? (
                <>
                  <div className="font-medium">{line.item.productName}</div>
                  {line.item.hasOptions ? (
                    <div className="text-sm text-[var(--muted)]">{line.item.variant.name}</div>
                  ) : null}
                  <div className="text-sm text-[var(--muted)]">
                    {formatMoney(line.item.variant.unitPriceAmount, line.item.variant.currency)} each
                  </div>
                </>
              ) : (
                <>
                  <div className="font-medium">{line.skuCode}</div>
                  <div className="text-sm text-rose-200">No longer available</div>
                </>
              )}
            </div>
            {line.item ? (
              <form action={updateQuantity} className="flex items-center gap-2">
                <input type="hidden" name="skuCode" value={line.skuCode} />
                <label className="sr-only" htmlFor={`quantity-${line.skuCode}`}>
                  Quantity
                </label>
                <select
                  id={`quantity-${line.skuCode}`}
                  name="quantity"
                  defaultValue={line.quantity}
                  className="rounded-md border border-[var(--border)] bg-black/20 px-2 py-1.5 text-sm"
                >
                  {quantities.map((quantity) => (
                    <option key={quantity} value={quantity}>
                      {quantity}
                    </option>
                  ))}
                </select>
                <button type="submit" className={buttonClass}>
                  Update
                </button>
              </form>
            ) : null}
            <div className="w-28 text-right tabular-nums">
              {line.item ? formatMoney(line.quantity * line.item.variant.unitPriceAmount, line.item.variant.currency) : "—"}
            </div>
            <form action={removeFromBasket}>
              <input type="hidden" name="skuCode" value={line.skuCode} />
              <button type="submit" className={buttonClass}>
                Remove
              </button>
            </form>
          </li>
        ))}
      </ul>

      <div className="flex flex-wrap items-center justify-between gap-4">
        <Link href="/" className="text-sm text-[var(--accent)] underline-offset-4 hover:underline">
          Continue shopping
        </Link>
        <div className="flex items-center gap-4">
          <span className="text-lg font-semibold tabular-nums">Total {formatMoney(total, currency)}</span>
          <form action={placeOrder}>
            <button
              type="submit"
              disabled={!canCheckout}
              className="rounded-md bg-sky-400/90 px-5 py-2.5 text-sm font-medium text-slate-950 hover:bg-sky-300 disabled:cursor-not-allowed disabled:opacity-50"
            >
              Place order
            </button>
          </form>
        </div>
      </div>
      <p className="text-xs text-[var(--muted)]">
        Demo checkout: no payment details are taken. Payment is authorised by a simulated provider.
      </p>
    </div>
  );
}
