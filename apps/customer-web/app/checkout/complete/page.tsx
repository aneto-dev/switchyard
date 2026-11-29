import type { Metadata } from "next";
import Link from "next/link";
import { redirect } from "next/navigation";
import { readLastOrder } from "@/lib/basket";
import { formatMoney } from "@/lib/format";

export const metadata: Metadata = { title: "Order received" };

export default async function CheckoutCompletePage() {
  const order = await readLastOrder();

  if (!order) {
    redirect("/");
  }

  return (
    <div className="max-w-xl space-y-4">
      <h1 className="text-2xl font-semibold tracking-tight">Thanks, we&apos;ve received your order</h1>
      <dl className="grid grid-cols-2 gap-4 rounded-lg border border-[var(--border)] p-5">
        <div>
          <dt className="text-xs uppercase tracking-wide text-[var(--muted)]">Order number</dt>
          <dd className="mt-1 font-mono">{order.orderNumber}</dd>
        </div>
        <div>
          <dt className="text-xs uppercase tracking-wide text-[var(--muted)]">Total</dt>
          <dd className="mt-1 tabular-nums">{formatMoney(order.totalAmount, order.currency)}</dd>
        </div>
      </dl>
      <p className="text-sm leading-6 text-[var(--muted)]">
        We&apos;re now reserving stock and authorising payment. Your order is confirmed once both succeed.
      </p>
      <div className="flex gap-6">
        <Link
          href={`/orders/${order.orderId}`}
          className="text-sm text-[var(--accent)] underline-offset-4 hover:underline"
        >
          Track this order
        </Link>
        <Link href="/" className="text-sm text-[var(--accent)] underline-offset-4 hover:underline">
          Continue shopping
        </Link>
      </div>
    </div>
  );
}
