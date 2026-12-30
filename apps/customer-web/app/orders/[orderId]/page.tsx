import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { formatMoney } from "@/lib/format";
import {
  getMyOrder,
  getMyOrderTimeline,
  problemExplanations,
  returnStateExplanations,
  returnStateLabels,
  stateExplanations,
} from "@/lib/orders-api";
import { OrderStateBadge } from "../order-state-badge";
import { submitCancellation } from "./actions";
import { OrderTimeline } from "./order-timeline";

export const metadata: Metadata = { title: "Order" };

type Params = Promise<{ orderId: string }>;
type SearchParams = Promise<Record<string, string | string[] | undefined>>;

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const dateFormat = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

function formatDate(value: string | null): string {
  return value ? `${dateFormat.format(new Date(value))} UTC` : "—";
}

export default async function MyOrderPage({ params, searchParams }: { params: Params; searchParams: SearchParams }) {
  const { orderId } = await params;
  const { notice } = await searchParams;

  if (!guidPattern.test(orderId)) {
    notFound();
  }

  const [result, timeline] = await Promise.all([getMyOrder(orderId), getMyOrderTimeline(orderId)]);

  // Someone else's order, an unknown ID and an expired session all look the same here.
  if (result.kind !== "ok") {
    notFound();
  }

  const order = result.value;
  const canReturn = order.lines.some((line) => line.returnableQuantity > 0);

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

      {notice === "cancelled" ? (
        <p role="status" className="rounded-md border border-emerald-400/40 bg-emerald-400/10 px-4 py-3 text-sm text-emerald-100">
          Order cancelled. The payment we were holding will be released.
        </p>
      ) : null}
      {notice === "cancel-rejected" ? (
        <p role="alert" className="rounded-md border border-amber-400/40 bg-amber-400/10 px-4 py-3 text-sm text-amber-100">
          We couldn&apos;t cancel this order. We may already have started preparing it.
        </p>
      ) : null}
      {notice === "return-requested" ? (
        <p role="status" className="rounded-md border border-emerald-400/40 bg-emerald-400/10 px-4 py-3 text-sm text-emerald-100">
          Return requested. Send the items back and we&apos;ll refund you once they arrive.
        </p>
      ) : null}
      {notice === "return-rejected" ? (
        <p role="alert" className="rounded-md border border-amber-400/40 bg-amber-400/10 px-4 py-3 text-sm text-amber-100">
          We couldn&apos;t accept that return. The items may already be on their way back. Please check below and try again.
        </p>
      ) : null}

      <div
        className={`rounded-lg border px-5 py-4 text-sm leading-6 ${
          order.state === "NotCompleted" ? "border-rose-400/40 bg-rose-400/10" : "border-[var(--border)]"
        }`}
      >
        <p>{stateExplanations[order.state]}</p>
        {order.problem ? <p className="mt-1 text-[var(--muted)]">{problemExplanations[order.problem]}</p> : null}
        {order.canCancel ? (
          <form action={submitCancellation} className="mt-3 flex flex-wrap items-center gap-3">
            <input type="hidden" name="orderId" value={order.orderId} />
            {/* A fresh request ID per render: submitting this form twice cancels only once. */}
            <input type="hidden" name="requestId" value={crypto.randomUUID()} />
            <button
              type="submit"
              className="rounded-md border border-rose-400/50 bg-rose-400/10 px-3 py-1.5 text-sm font-medium text-rose-100 hover:bg-rose-400/20"
            >
              Cancel order
            </button>
            <span className="text-[var(--muted)]">You can cancel until we start preparing it.</span>
          </form>
        ) : null}
      </div>

      <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)]">
        {order.lines.map((line) => (
          <li key={line.orderLineId} className="flex flex-wrap items-center gap-4 px-4 py-3 text-sm">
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

      {order.returns.length > 0 || canReturn ? (
        <section className="space-y-2">
          <div className="flex flex-wrap items-center gap-3">
            <h2 className="flex-1 text-lg font-semibold">Returns</h2>
            {canReturn ? (
              <Link
                href={`/orders/${order.orderId}/return`}
                className="rounded-md border border-sky-400/50 bg-sky-400/10 px-3 py-1.5 text-sm font-medium text-sky-100 hover:bg-sky-400/20"
              >
                Return items
              </Link>
            ) : null}
          </div>
          {order.returns.length === 0 ? (
            <p className="text-sm text-[var(--muted)]">You can return delivered items here.</p>
          ) : (
            <ul className="divide-y divide-[var(--border)] rounded-lg border border-[var(--border)] text-sm">
              {order.returns.map((item) => (
                <li key={item.returnRequestId} className="space-y-1 px-4 py-3">
                  <div className="flex flex-wrap gap-x-6 gap-y-1">
                    <span className="font-medium">{returnStateLabels[item.state]}</span>
                    <span>
                      {item.itemQuantity} {item.itemQuantity === 1 ? "item" : "items"}
                    </span>
                    {item.refundAmount > 0 ? (
                      <span className="tabular-nums">Refund {formatMoney(item.refundAmount, item.currency)}</span>
                    ) : null}
                    <span className="text-[var(--muted)]">Requested {formatDate(item.requestedAtUtc)}</span>
                  </div>
                  <p className="text-[var(--muted)]">{returnStateExplanations[item.state]}</p>
                </li>
              ))}
            </ul>
          )}
        </section>
      ) : null}

      {timeline.kind === "ok" ? (
        <OrderTimeline
          orderId={order.orderId}
          timeline={timeline.value}
          notice={typeof notice === "string" ? notice : undefined}
          // Returns hears about a delivery through a message, so the return button appears a little later.
          waitingForReturns={order.state === "Delivered" && !canReturn && order.returns.length === 0}
        />
      ) : null}
    </div>
  );
}
