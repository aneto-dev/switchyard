import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { formatMoney } from "@/lib/format";
import { getMyOrder, problemExplanations, stateExplanations } from "@/lib/orders-api";
import { OrderStateBadge } from "../order-state-badge";

export const metadata: Metadata = { title: "Order" };

type Params = Promise<{ orderId: string }>;

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const dateFormat = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

function formatDate(value: string | null): string {
  return value ? `${dateFormat.format(new Date(value))} UTC` : "—";
}

export default async function MyOrderPage({ params }: { params: Params }) {
  const { orderId } = await params;

  if (!guidPattern.test(orderId)) {
    notFound();
  }

  const result = await getMyOrder(orderId);

  // Someone else's order, an unknown ID and an expired session all look the same here.
  if (result.kind !== "ok") {
    notFound();
  }

  const order = result.value;

  return (
    <div className="max-w-3xl space-y-6">
      <div>
        <Link href="/orders" className="text-sm text-[var(--muted)] underline-offset-4 hover:underline">
          ← My orders
        </Link>
        <div className="mt-3 flex flex-wrap items-center gap-3">
          <h1 className="font-mono text-2xl font-semibold tracking-tight">{order.orderNumber}</h1>
          <OrderStateBadge state={order.state} />
        </div>
        <p className="mt-2 text-sm text-[var(--muted)]">Placed {formatDate(order.createdAtUtc)}</p>
      </div>

      <div
        className={`rounded-lg border px-5 py-4 text-sm leading-6 ${
          order.state === "NotCompleted" ? "border-rose-400/40 bg-rose-400/10" : "border-[var(--border)]"
        }`}
      >
        <p>{stateExplanations[order.state]}</p>
        {order.problem ? <p className="mt-1 text-[var(--muted)]">{problemExplanations[order.problem]}</p> : null}
      </div>

      <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)]">
        {order.lines.map((line) => (
          <li key={line.skuCode} className="flex flex-wrap items-center gap-4 px-4 py-3 text-sm">
            <span className="flex-1">{line.productName}</span>
            <span className="text-[var(--muted)]">
              {line.quantity} × {formatMoney(line.unitPriceAmount, line.currency)}
            </span>
            <span className="w-28 text-right tabular-nums">{formatMoney(line.lineTotalAmount, line.currency)}</span>
          </li>
        ))}
        <li className="flex px-4 py-3 text-sm font-semibold">
          <span className="flex-1">Total</span>
          <span className="tabular-nums">{formatMoney(order.totalAmount, order.currency)}</span>
        </li>
      </ul>

      {order.shipments.length > 0 ? (
        <section className="space-y-2">
          <h2 className="text-lg font-semibold">Delivery</h2>
          <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)] text-sm">
            {order.shipments.map((shipment, index) => (
              <li key={index} className="flex flex-wrap gap-x-6 gap-y-1 px-4 py-3">
                <span>
                  {shipment.itemQuantity} {shipment.itemQuantity === 1 ? "item" : "items"}
                </span>
                <span className="text-[var(--muted)]">Dispatched {formatDate(shipment.dispatchedAtUtc)}</span>
                <span className="text-[var(--muted)]">Delivered {formatDate(shipment.deliveredAtUtc)}</span>
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </div>
  );
}
