import type { Metadata } from "next";
import Link from "next/link";
import { notFound, redirect } from "next/navigation";
import { getMyOrder } from "@/lib/orders-api";
import { submitReturnRequest } from "./actions";

export const metadata: Metadata = { title: "Return items" };

type Params = Promise<{ orderId: string }>;
type SearchParams = Promise<Record<string, string | string[] | undefined>>;

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export default async function ReturnItemsPage({ params, searchParams }: { params: Params; searchParams: SearchParams }) {
  const { orderId } = await params;
  const { error } = await searchParams;

  if (!guidPattern.test(orderId)) {
    notFound();
  }

  const result = await getMyOrder(orderId);

  if (result.kind !== "ok") {
    notFound();
  }

  const order = result.value;
  const returnable = order.lines.filter((line) => line.returnableQuantity > 0);

  if (returnable.length === 0) {
    redirect(`/orders/${orderId}`);
  }

  return (
    <div className="max-w-3xl space-y-6">
      <div>
        <Link href={`/orders/${orderId}`} className="text-sm text-[var(--muted)] underline-offset-4 hover:underline">
          ← {order.orderNumber}
        </Link>
        <h1 className="mt-3 text-2xl font-semibold tracking-tight">Return items</h1>
        <p className="mt-2 text-sm text-[var(--muted)]">
          Choose what you&apos;re sending back. We&apos;ll refund each item once it arrives.
        </p>
      </div>

      {error === "nothing-selected" ? (
        <p role="alert" className="rounded-md border border-amber-400/40 bg-amber-400/10 px-4 py-3 text-sm text-amber-100">
          Choose at least one item to return.
        </p>
      ) : null}

      {/* A fresh request ID per render: submitting this form twice asks only once. */}
      <form action={submitReturnRequest} className="space-y-4">
        <input type="hidden" name="orderId" value={orderId} />
        <input type="hidden" name="requestId" value={crypto.randomUUID()} />
        <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)]">
          {returnable.map((line) => (
            <li key={line.orderLineId} className="flex flex-wrap items-center gap-4 px-4 py-3 text-sm">
              <label htmlFor={`quantity-${line.orderLineId}`} className="flex-1">
                {line.productName}
                <span className="block text-xs text-[var(--muted)]">
                  {line.returnableQuantity} can be returned
                </span>
              </label>
              <select
                id={`quantity-${line.orderLineId}`}
                name={`quantity:${line.orderLineId}`}
                defaultValue="0"
                className="rounded-md border border-[var(--border)] bg-transparent px-2 py-1 tabular-nums"
              >
                {Array.from({ length: line.returnableQuantity + 1 }, (_, quantity) => (
                  <option key={quantity} value={quantity} className="bg-slate-900">
                    {quantity}
                  </option>
                ))}
              </select>
            </li>
          ))}
        </ul>
        <button
          type="submit"
          className="rounded-md bg-sky-400/90 px-5 py-2.5 text-sm font-medium text-slate-950 hover:bg-sky-300"
        >
          Request return
        </button>
      </form>
    </div>
  );
}
