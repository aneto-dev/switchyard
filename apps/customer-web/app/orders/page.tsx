import type { Metadata } from "next";
import Link from "next/link";
import { formatMoney } from "@/lib/format";
import { listMyOrders } from "@/lib/orders-api";
import { OrderStateBadge } from "./order-state-badge";

export const metadata: Metadata = { title: "My orders" };

const dateFormat = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

export default async function MyOrdersPage() {
  const result = await listMyOrders();
  const orders = result.kind === "ok" ? result.value : [];

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">My orders</h1>
        <p className="mt-1 text-sm text-[var(--muted)]">Orders placed in this browser during your demo session.</p>
      </div>

      {orders.length === 0 ? (
        <p className="rounded-md border border-[var(--border)] px-4 py-6 text-sm text-[var(--muted)]">
          {result.kind === "noSession"
            ? "You haven't placed any orders in this browser yet, or your demo session has expired."
            : "You haven't placed any orders yet."}{" "}
          <Link href="/" className="text-[var(--accent)] underline-offset-4 hover:underline">
            Start shopping
          </Link>
        </p>
      ) : (
        <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)]">
          {orders.map((order) => (
            <li key={order.orderId}>
              <Link
                href={`/orders/${order.orderId}`}
                className="flex flex-wrap items-center gap-x-6 gap-y-2 px-4 py-4 hover:bg-white/[0.03]"
              >
                <span className="font-mono text-[var(--accent)]">{order.orderNumber}</span>
                <OrderStateBadge state={order.state} />
                <span className="text-sm text-[var(--muted)]">{dateFormat.format(new Date(order.createdAtUtc))} UTC</span>
                <span className="ml-auto tabular-nums">{formatMoney(order.totalAmount, order.currency)}</span>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
