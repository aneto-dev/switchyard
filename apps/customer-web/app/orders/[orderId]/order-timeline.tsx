import type { DemoStep, OrderTimelineView, TimelineEntry, TimelineStep } from "@/lib/orders-api";
import { submitDemoStep } from "./actions";
import { RefreshWhileWorking } from "./refresh-while-working";

type Copy = { service: string; done: string; pending: string; problem?: string; detail: string };

// What each step shows about the system, for someone looking at the project rather than shopping.
const copy: Record<TimelineStep, Copy> = {
  OrderPlaced: {
    service: "Ordering",
    done: "Order placed",
    pending: "Placing the order",
    detail: "The order and the messages it needs to send are saved together, so neither can be lost without the other.",
  },
  StockReserved: {
    service: "Inventory",
    done: "Stock reserved",
    pending: "Reserving stock",
    problem: "Not enough stock",
    detail: "Inventory holds the items for a limited time. If one is short, whatever was held is given back.",
  },
  PaymentAuthorised: {
    service: "Payments",
    done: "Payment authorised",
    pending: "Authorising payment",
    problem: "Payment not authorised",
    detail: "The money is held, not taken. If the provider doesn't answer, Payments asks again instead of guessing.",
  },
  OrderConfirmed: {
    service: "Ordering",
    done: "Order confirmed",
    pending: "Confirming the order",
    detail: "Only once stock and payment are both secured. Fulfilment is then told about the order.",
  },
  Packed: {
    service: "Fulfilment",
    done: "Items packed",
    pending: "Waiting to be packed",
    detail: "An operator prepares and packs the items in the operations site.",
  },
  Dispatched: {
    service: "Fulfilment",
    done: "Shipment dispatched",
    pending: "Waiting to be dispatched",
    detail: "Sending the first shipment is what asks Payments to take the money.",
  },
  PaymentTaken: {
    service: "Payments",
    done: "Payment taken",
    pending: "Taking payment",
    problem: "Payment could not be taken",
    detail: "The held amount is captured once, even if the request to do it arrives twice.",
  },
  Delivered: {
    service: "Fulfilment",
    done: "Shipment delivered",
    pending: "On its way",
    detail: "Returns opens for these items once they have been delivered.",
  },
  OrderCancelled: {
    service: "Fulfilment",
    done: "Order cancelled",
    pending: "Cancelling the order",
    detail: "Fulfilment decides, because it knows whether anything has been prepared yet.",
  },
  StockReleaseRequested: {
    service: "Ordering",
    done: "Asked Inventory to release the items",
    pending: "Asking Inventory to release the items",
    detail: "Each finished step has a matching step that undoes it, so no stock stays held for nothing.",
  },
  PaymentReleaseRequested: {
    service: "Ordering",
    done: "Asked Payments to release the money",
    pending: "Asking Payments to release the money",
    detail: "The payment was only held, so it is released rather than refunded.",
  },
  OrderNotCompleted: {
    service: "Ordering",
    done: "Order closed",
    pending: "Closing the order",
    problem: "Order not completed",
    detail: "The order ends here and nothing is charged.",
  },
  ReturnRequested: {
    service: "Returns",
    done: "Return requested",
    pending: "Requesting a return",
    detail: "Returns checks what was delivered and what is already on its way back.",
  },
  ReturnReceived: {
    service: "Returns",
    done: "Returned items received",
    pending: "Waiting for the returned items",
    detail: "An operator records the items arriving, which starts the refund.",
  },
  Refunded: {
    service: "Payments",
    done: "Refund paid",
    pending: "Paying the refund",
    problem: "Refund could not be paid",
    detail: "The amount comes from the prices saved with the order, not today's prices.",
  },
};

const demoStepCopy: Record<DemoStep, { button: string; explanation: string }> = {
  Pack: { button: "Pack the items", explanation: "Your order is waiting for someone to pack it." },
  Dispatch: { button: "Dispatch the shipment", explanation: "The items are packed and waiting to be sent." },
  Deliver: { button: "Mark as delivered", explanation: "The shipment is on its way." },
  ReceiveReturn: { button: "Receive the return", explanation: "Your return is waiting to arrive back at the warehouse." },
};

const markers: Record<TimelineEntry["status"], string> = {
  Done: "border-emerald-400 bg-emerald-400",
  InProgress: "animate-pulse border-sky-300 bg-sky-300 motion-reduce:animate-none",
  Waiting: "border-[var(--muted)] bg-[var(--background)]",
  Problem: "border-rose-400 bg-rose-400",
};

const timeFormat = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "medium", timeZone: "UTC" });

function title({ step, status }: TimelineEntry): string {
  const { done, pending, problem } = copy[step];

  return status === "Done" ? done : status === "Problem" ? (problem ?? done) : pending;
}

type Props = { orderId: string; timeline: OrderTimelineView; notice?: string; waitingForReturns: boolean };

export function OrderTimeline({ orderId, timeline: { steps, nextDemoStep }, notice, waitingForReturns }: Props) {
  const working = waitingForReturns || steps.some((entry) => entry.status === "InProgress");

  return (
    <section id="behind-the-scenes" className="scroll-mt-4 space-y-3">
      <div>
        <h2 className="text-lg font-semibold">Behind the scenes</h2>
        <p className="mt-1 text-sm text-[var(--muted)]">
          How Switchyard handled this order. Each service keeps its own data, and they tell each other what happened with
          messages.
        </p>
      </div>
      {notice === "step-rejected" ? (
        <p role="alert" className="rounded-md border border-amber-400/40 bg-amber-400/10 px-4 py-3 text-sm text-amber-100">
          That step didn&apos;t go through. The order may have moved on already, so check where it is now.
        </p>
      ) : null}
      {nextDemoStep ? (
        <form
          action={submitDemoStep}
          className="flex flex-wrap items-center gap-x-4 gap-y-3 rounded-lg border border-sky-400/40 bg-sky-400/10 px-5 py-4 text-sm"
        >
          <input type="hidden" name="orderId" value={orderId} />
          <input type="hidden" name="step" value={nextDemoStep} />
          {notice ? <input type="hidden" name="clearNotice" value="true" /> : null}
          {/* A fresh request ID per render: submitting this form twice acts only once. */}
          <input type="hidden" name="requestId" value={crypto.randomUUID()} />
          <div className="min-w-60 flex-1 leading-6">
            <p className="font-medium">{demoStepCopy[nextDemoStep].explanation}</p>
            <p className="text-[var(--muted)]">
              This is a demo with no real warehouse, so you can do that part yourself. In a real shop, only staff could.
            </p>
          </div>
          <button
            type="submit"
            className="rounded-md bg-sky-300 px-3 py-1.5 font-medium text-slate-950 hover:bg-sky-200"
          >
            {demoStepCopy[nextDemoStep].button}
          </button>
        </form>
      ) : null}
      <ol className="rounded-lg border border-[var(--border)] px-5 py-5 text-sm">
        {steps.map((entry, index) => (
          <li key={index} className="relative pb-6 pl-7 last:pb-0">
            {index < steps.length - 1 ? (
              <span aria-hidden className="absolute bottom-0 left-[5px] top-3 w-0.5 bg-[var(--border)]" />
            ) : null}
            <span aria-hidden className={`absolute left-0 top-1 size-3 rounded-full border-2 ${markers[entry.status]}`} />
            <div className="flex flex-wrap items-baseline gap-x-3 gap-y-0.5">
              <span className="font-medium">{title(entry)}</span>
              <span className="text-xs text-[var(--accent)]">{copy[entry.step].service}</span>
              {entry.occurredAtUtc ? (
                <time dateTime={entry.occurredAtUtc} className="text-xs tabular-nums text-[var(--muted)] sm:ml-auto">
                  {timeFormat.format(new Date(entry.occurredAtUtc))} UTC
                </time>
              ) : null}
            </div>
            <p className="mt-1 leading-6 text-[var(--muted)]">{copy[entry.step].detail}</p>
          </li>
        ))}
      </ol>
      {/* A new step remounts this, so an order that keeps moving keeps refreshing. */}
      {working ? <RefreshWhileWorking key={steps.map((entry) => entry.step + entry.status).join()} /> : null}
    </section>
  );
}
