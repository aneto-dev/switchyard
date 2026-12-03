import { Identifier } from "@/app/components/detail-fields";
import { StateBadge } from "@/app/components/state-badge";
import { formatDateTime, formatMoney } from "@/lib/format";
import type { OrderLine, OrderReturns, ReturnAction } from "@/lib/operations-api";
import { actionButtonClass } from "./action-styles";
import { performAuthoriseReturn, performReceiveReturn } from "./actions";

// Fresh action IDs per render: submitting the same form twice replays instead of acting twice.
function AuthoriseForm({ orderId, action }: { orderId: string; action: ReturnAction }) {
  if (!action.enabled) {
    return <span className="text-xs text-[var(--muted)]">{action.disabledReason}</span>;
  }

  return (
    <form action={performAuthoriseReturn} className="flex items-center justify-end gap-2">
      <input type="hidden" name="orderId" value={orderId} />
      <input type="hidden" name="orderLineId" value={action.orderLineId ?? ""} />
      <input type="hidden" name="actionId" value={crypto.randomUUID()} />
      <label className="sr-only" htmlFor={`return-quantity-${action.orderLineId}`}>
        Quantity to return
      </label>
      <input
        id={`return-quantity-${action.orderLineId}`}
        name="quantity"
        type="number"
        min={1}
        max={action.quantity}
        defaultValue={action.quantity}
        required
        className="w-16 rounded-md border border-[var(--border)] bg-transparent px-2 py-1 text-right text-xs tabular-nums"
      />
      <button type="submit" className={actionButtonClass}>
        Authorise return
      </button>
    </form>
  );
}

function ReceiveForm({ orderId, action }: { orderId: string; action: ReturnAction }) {
  if (!action.enabled) {
    return <span className="text-xs text-[var(--muted)]">{action.disabledReason}</span>;
  }

  return (
    <form action={performReceiveReturn}>
      <input type="hidden" name="orderId" value={orderId} />
      <input type="hidden" name="returnRequestId" value={action.returnRequestId ?? ""} />
      <input type="hidden" name="actionId" value={crypto.randomUUID()} />
      <button type="submit" className={actionButtonClass}>
        Receive {action.quantity} {action.quantity === 1 ? "item" : "items"}
      </button>
    </form>
  );
}

export function ReturnsSection({ returns, orderLines }: { returns: OrderReturns | null; orderLines: OrderLine[] }) {
  if (!returns) {
    return (
      <section className="space-y-3">
        <h2 className="text-lg font-semibold">Returns and refunds</h2>
        <p className="rounded-lg border border-[var(--border)] px-5 py-4 text-sm text-[var(--muted)]">
          Nothing to return yet. Returns opens once a shipment for this order is delivered.
        </p>
      </section>
    );
  }

  // Returns stores order line IDs only; names come from the Ordering order lines on this page.
  const linesById = new Map(orderLines.map((line) => [line.orderLineId, line]));
  const authoriseByLine = new Map(
    returns.actions.filter((action) => action.kind === "Authorise").map((action) => [action.orderLineId, action]),
  );
  const receiveByRequest = new Map(
    returns.actions.filter((action) => action.kind === "Receive").map((action) => [action.returnRequestId, action]),
  );
  const lines = [...returns.lines].sort(
    (left, right) =>
      orderLines.findIndex((line) => line.orderLineId === left.orderLineId) -
      orderLines.findIndex((line) => line.orderLineId === right.orderLineId),
  );

  return (
    <section className="space-y-4">
      <h2 className="text-lg font-semibold">Returns and refunds</h2>

      <div className="overflow-x-auto rounded-lg border border-[var(--border)]">
        <table className="w-full min-w-[48rem] text-left text-sm">
          <thead className="bg-white/5 text-xs uppercase tracking-wide text-[var(--muted)]">
            <tr>
              <th className="px-4 py-3 font-medium">Product</th>
              <th className="px-4 py-3 text-right font-medium">Delivered</th>
              <th className="px-4 py-3 text-right font-medium">Awaiting return</th>
              <th className="px-4 py-3 text-right font-medium">Returned</th>
              <th className="px-4 py-3 text-right font-medium">Return</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-[var(--border)]">
            {lines.map((line) => {
              const orderLine = linesById.get(line.orderLineId);

              return (
                <tr key={line.orderLineId}>
                  <td className="px-4 py-3">
                    <div>{orderLine?.productName ?? "Unknown line"}</div>
                    <div className="font-mono text-xs text-[var(--muted)]">{orderLine?.skuCode ?? line.orderLineId}</div>
                  </td>
                  <td className="px-4 py-3 text-right tabular-nums">{line.deliveredQuantity}</td>
                  <td className="px-4 py-3 text-right tabular-nums">{line.authorisedReturnQuantity}</td>
                  <td className="px-4 py-3 text-right tabular-nums">{line.returnedQuantity}</td>
                  <td className="px-4 py-3 text-right">
                    {authoriseByLine.has(line.orderLineId) ? (
                      <AuthoriseForm orderId={returns.orderId} action={authoriseByLine.get(line.orderLineId)!} />
                    ) : null}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      {returns.requests.length === 0 ? (
        <p className="text-sm text-[var(--muted)]">No return requests.</p>
      ) : (
        <div className="space-y-3">
          {returns.requests.map((request) => (
            <div key={request.returnRequestId} className="rounded-lg border border-[var(--border)]">
              <div className="flex flex-wrap items-center gap-3 border-b border-[var(--border)] px-4 py-3 text-sm">
                <span className="font-medium">Return request</span>
                <StateBadge state={request.status} />
                <span className="tabular-nums">
                  {request.quantity} {request.quantity === 1 ? "item" : "items"}
                </span>
                <span className="text-[var(--muted)]">{formatDateTime(request.requestedAtUtc)}</span>
                <div className="ml-auto">
                  {receiveByRequest.has(request.returnRequestId) ? (
                    <ReceiveForm orderId={returns.orderId} action={receiveByRequest.get(request.returnRequestId)!} />
                  ) : null}
                </div>
              </div>
              {request.receipts.length === 0 ? (
                <p className="px-4 py-3 text-sm text-[var(--muted)]">Nothing received yet.</p>
              ) : (
                <div className="overflow-x-auto">
                  <table className="w-full min-w-[48rem] text-left text-sm">
                    <thead className="text-xs uppercase tracking-wide text-[var(--muted)]">
                      <tr>
                        <th className="px-4 py-2 font-medium">Received</th>
                        <th className="px-4 py-2 text-right font-medium">Items</th>
                        <th className="px-4 py-2 font-medium">Refund</th>
                        <th className="px-4 py-2 text-right font-medium">Amount</th>
                        <th className="px-4 py-2 font-medium">Provider reference</th>
                        <th className="px-4 py-2 font-medium">Refund updated</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-[var(--border)]">
                      {request.receipts.map((receipt) => (
                        <tr key={receipt.returnReceiptId}>
                          <td className="px-4 py-3 text-[var(--muted)]">{formatDateTime(receipt.receivedAtUtc)}</td>
                          <td className="px-4 py-3 text-right tabular-nums">{receipt.quantity}</td>
                          <td className="px-4 py-3">
                            {receipt.refund ? (
                              <StateBadge state={receipt.refund.status} />
                            ) : (
                              <span className="text-[var(--muted)]">Not started</span>
                            )}
                          </td>
                          <td className="px-4 py-3 text-right tabular-nums">
                            {receipt.refund ? formatMoney(receipt.refund.amount, receipt.refund.currency) : "—"}
                          </td>
                          <td className="px-4 py-3">
                            <Identifier value={receipt.refund?.providerReference ?? null} />
                          </td>
                          <td className="px-4 py-3 text-[var(--muted)]">
                            {formatDateTime(receipt.refund?.updatedAtUtc ?? null)}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          ))}
        </div>
      )}
    </section>
  );
}
