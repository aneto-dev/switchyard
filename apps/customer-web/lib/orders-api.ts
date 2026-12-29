import { currentDemoSessionToken } from "./demo-session";

export type CustomerOrderState = "Processing" | "Delayed" | "Confirmed" | "Shipped" | "Delivered" | "NotCompleted" | "Cancelled";

export type CustomerOrderSummary = {
  orderId: string;
  orderNumber: string;
  state: CustomerOrderState;
  totalAmount: number;
  currency: string;
  createdAtUtc: string;
};

export type CustomerReturnState = "Requested" | "Received" | "Refunded" | "RefundDelayed";

export type CustomerOrderLine = {
  orderLineId: string;
  skuCode: string;
  productName: string;
  quantity: number;
  unitPriceAmount: number;
  lineTotalAmount: number;
  currency: string;
  // Delivered, and not already returned or on its way back.
  returnableQuantity: number;
};

export type CustomerReturn = {
  returnRequestId: string;
  state: CustomerReturnState;
  itemQuantity: number;
  refundAmount: number;
  currency: string;
  requestedAtUtc: string;
};

export type CustomerOrder = CustomerOrderSummary & {
  problem: "OutOfStock" | "PaymentDeclined" | "PaymentWindowExpired" | "Unknown" | null;
  lines: CustomerOrderLine[];
  shipments: { itemQuantity: number; dispatchedAtUtc: string | null; deliveredAtUtc: string | null }[];
  returns: CustomerReturn[];
  // Confirmed, and nothing has been prepared yet.
  canCancel: boolean;
};

export type OrdersResult<T> = { kind: "ok"; value: T } | { kind: "noSession" } | { kind: "notFound" };

const apiBaseUrl = process.env.SWITCHYARD_API_URL ?? "http://localhost:5000";

async function getForSession<T>(path: string): Promise<OrdersResult<T>> {
  const token = await currentDemoSessionToken();

  if (!token) {
    return { kind: "noSession" };
  }

  const response = await fetch(new URL(path, apiBaseUrl), {
    headers: { Authorization: `DemoSession ${token}` },
    cache: "no-store",
  });

  // An expired or removed session can no longer see the orders it placed.
  if (response.status === 401) {
    return { kind: "noSession" };
  }

  if (response.status === 404) {
    return { kind: "notFound" };
  }

  if (!response.ok) {
    throw new Error(`Loading orders failed with status ${response.status}.`);
  }

  return { kind: "ok", value: (await response.json()) as T };
}

export function listMyOrders(): Promise<OrdersResult<CustomerOrderSummary[]>> {
  return getForSession<CustomerOrderSummary[]>("/api/customer/orders");
}

export function getMyOrder(orderId: string): Promise<OrdersResult<CustomerOrder>> {
  return getForSession<CustomerOrder>(`/api/customer/orders/${encodeURIComponent(orderId)}`);
}

export type TimelineStep =
  | "OrderPlaced"
  | "StockReserved"
  | "PaymentAuthorised"
  | "OrderConfirmed"
  | "Packed"
  | "Dispatched"
  | "PaymentTaken"
  | "Delivered"
  | "OrderCancelled"
  | "StockReleaseRequested"
  | "PaymentReleaseRequested"
  | "OrderNotCompleted"
  | "ReturnRequested"
  | "ReturnReceived"
  | "Refunded";

// InProgress is waiting for one of the services, Waiting for a person.
export type TimelineEntry = {
  step: TimelineStep;
  status: "Done" | "InProgress" | "Waiting" | "Problem";
  occurredAtUtc: string | null;
};

export const demoSteps = ["Pack", "Dispatch", "Deliver", "ReceiveReturn"] as const;

export type DemoStep = (typeof demoSteps)[number];

// nextDemoStep is null while a service is working, when nothing is left, or when the demo has it turned off.
export type OrderTimelineView = { steps: TimelineEntry[]; nextDemoStep: DemoStep | null };

export function getMyOrderTimeline(orderId: string): Promise<OrdersResult<OrderTimelineView>> {
  return getForSession<OrderTimelineView>(`/api/customer/orders/${encodeURIComponent(orderId)}/timeline`);
}

export type ReturnRequestResult = "requested" | "rejected" | "noSession" | "notFound";

// Must run inside a server action. The request ID comes from the form, so submitting it twice
// replays the same request instead of asking twice.
export async function requestReturn(
  orderId: string,
  requestId: string,
  lines: { orderLineId: string; quantity: number }[],
): Promise<ReturnRequestResult> {
  const token = await currentDemoSessionToken();

  if (!token) {
    return "noSession";
  }

  const response = await fetch(new URL(`/api/customer/orders/${encodeURIComponent(orderId)}/returns`, apiBaseUrl), {
    method: "POST",
    headers: { "Content-Type": "application/json", Authorization: `DemoSession ${token}` },
    body: JSON.stringify({ requestId, lines }),
    cache: "no-store",
  });

  if (response.ok) {
    return "requested";
  }

  if (response.status === 401) {
    return "noSession";
  }

  if (response.status === 404) {
    return "notFound";
  }

  // 409: the items can no longer be returned. 429: too many requests in a short time.
  if (response.status === 409 || response.status === 429) {
    return "rejected";
  }

  throw new Error(`Requesting a return failed with status ${response.status}.`);
}

export type CancellationResult = "cancelled" | "rejected" | "noSession" | "notFound";

// Must run inside a server action. Like a return, the request ID comes from the form, so submitting
// it twice cancels only once.
export async function cancelOrder(orderId: string, requestId: string): Promise<CancellationResult> {
  const token = await currentDemoSessionToken();

  if (!token) {
    return "noSession";
  }

  const response = await fetch(new URL(`/api/customer/orders/${encodeURIComponent(orderId)}/cancellation`, apiBaseUrl), {
    method: "POST",
    headers: { "Content-Type": "application/json", Authorization: `DemoSession ${token}` },
    body: JSON.stringify({ requestId }),
    cache: "no-store",
  });

  if (response.ok) {
    return "cancelled";
  }

  if (response.status === 401) {
    return "noSession";
  }

  if (response.status === 404) {
    return "notFound";
  }

  // 409: preparation has started or the order is no longer cancellable. 429: too many requests.
  if (response.status === 409 || response.status === 429) {
    return "rejected";
  }

  throw new Error(`Cancelling the order failed with status ${response.status}.`);
}

export type DemoStepResult = "taken" | "rejected" | "noSession" | "notFound";

// Must run inside a server action. Plays the warehouse for the visitor's own order.
export async function takeDemoStep(orderId: string, requestId: string, step: DemoStep): Promise<DemoStepResult> {
  const token = await currentDemoSessionToken();

  if (!token) {
    return "noSession";
  }

  const response = await fetch(new URL(`/api/customer/orders/${encodeURIComponent(orderId)}/demo-steps`, apiBaseUrl), {
    method: "POST",
    headers: { "Content-Type": "application/json", Authorization: `DemoSession ${token}` },
    body: JSON.stringify({ requestId, step }),
    cache: "no-store",
  });

  if (response.ok) {
    return "taken";
  }

  if (response.status === 401) {
    return "noSession";
  }

  if (response.status === 404) {
    return "notFound";
  }

  // 409: the order has moved on, or isn't ready yet. 429: too many requests.
  if (response.status === 409 || response.status === 429) {
    return "rejected";
  }

  throw new Error(`Moving the order along failed with status ${response.status}.`);
}

export const returnStateLabels: Record<CustomerReturnState, string> = {
  Requested: "Return requested",
  Received: "Received",
  Refunded: "Refunded",
  RefundDelayed: "Refund taking a little longer",
};

export const returnStateExplanations: Record<CustomerReturnState, string> = {
  Requested: "Send the items back and we'll refund you once they arrive.",
  Received: "We've received your items and your refund is on its way.",
  Refunded: "Your refund has been paid.",
  RefundDelayed: "We're looking into your refund. There's nothing you need to do.",
};

export const stateLabels: Record<CustomerOrderState, string> = {
  Processing: "Processing",
  Delayed: "Taking a little longer",
  Confirmed: "Confirmed",
  Shipped: "Shipped",
  Delivered: "Delivered",
  NotCompleted: "Not completed",
  Cancelled: "Cancelled",
};

export const stateExplanations: Record<CustomerOrderState, string> = {
  Processing: "We're reserving stock and authorising payment.",
  Delayed: "We're still confirming your payment. There's nothing you need to do.",
  Confirmed: "Your order is confirmed and being prepared.",
  Shipped: "Your order is on its way.",
  Delivered: "Your order has been delivered.",
  NotCompleted: "We couldn't complete this order and you haven't been charged.",
  Cancelled: "You cancelled this order and you haven't been charged.",
};

export const problemExplanations: Record<NonNullable<CustomerOrder["problem"]>, string> = {
  OutOfStock: "Some items were out of stock.",
  PaymentDeclined: "Your payment was declined.",
  PaymentWindowExpired: "Payment took too long, so the items we were holding for you were released.",
  Unknown: "Something went wrong while placing it.",
};
