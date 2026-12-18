import { stateLabels, type CustomerOrderState } from "@/lib/orders-api";

const tones: Record<CustomerOrderState, string> = {
  Processing: "border-[var(--border)] bg-white/5 text-[var(--muted)]",
  Delayed: "border-amber-400/40 bg-amber-400/10 text-amber-200",
  Confirmed: "border-emerald-400/40 bg-emerald-400/10 text-emerald-200",
  Shipped: "border-sky-400/40 bg-sky-400/10 text-sky-200",
  Delivered: "border-emerald-400/40 bg-emerald-400/10 text-emerald-200",
  NotCompleted: "border-rose-400/40 bg-rose-400/10 text-rose-200",
  Cancelled: "border-[var(--border)] bg-white/5 text-[var(--muted)]",
};

export function OrderStateBadge({ state }: { state: CustomerOrderState }) {
  return (
    <span className={`inline-flex whitespace-nowrap rounded-full border px-2.5 py-0.5 text-xs font-medium ${tones[state]}`}>
      {stateLabels[state]}
    </span>
  );
}
