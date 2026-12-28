import { requireOperator } from "@/lib/auth/session";

// Server-side client for the Switchyard operations API. Only server components import this,
// so the API base URL and the operator's access token never reach the browser.

export const orderStatuses = ["Pending", "Confirmed", "Failed", "Cancelled"] as const;

export type OrderStatus = (typeof orderStatuses)[number];

// Ordering's placement workflow, in the order an order moves through it.
export const placementStates = [
  "Started",
  "AwaitingInventory",
  "AwaitingPayment",
  "PaymentIndeterminate",
  "Confirming",
  "Confirmed",
  "CompensatingInventory",
  "Failed",
  "NeedsAttention",
  "Cancelled",
] as const;

export type PlacementState = (typeof placementStates)[number];

export type OrderSummary = {
  orderId: string;
  orderNumber: string;
  status: OrderStatus;
  placementState: string | null;
  totalAmount: number;
  currency: string;
  lineCount: number;
  createdAtUtc: string;
  placementUpdatedAtUtc: string | null;
  // Ordering outbox messages for the order that have not been published yet.
  undeliveredMessageCount: number;
};

export type OrderPlacement = {
  state: string;
  startedAtUtc: string;
  updatedAtUtc: string;
  paymentAuthorisationRequestId: string | null;
};

export type PaymentAuthorisationOutcome = "Indeterminate" | "NeedsAttention" | "Authorised" | "Failed";

export type OrderPayment = {
  outcome: PaymentAuthorisationOutcome;
  requestId: string;
  paymentId: string | null;
  amount: number;
  currency: string;
  providerReference: string | null;
  reason: string | null;
  reconciliationAttemptCount: number | null;
  outcomeAtUtc: string;
  recordedAtUtc: string;
};

export type OrderLine = {
  orderLineId: string;
  skuCode: string;
  productName: string;
  quantity: number;
  unitPriceAmount: number;
  lineTotalAmount: number;
  currency: string;
  reservationState: string | null;
  reservationRequestId: string | null;
  reservationId: string | null;
  reservationExpiresAtUtc: string | null;
};

export type OrderDetail = {
  orderId: string;
  orderNumber: string;
  status: OrderStatus;
  totalAmount: number;
  currency: string;
  createdAtUtc: string;
  placement: OrderPlacement | null;
  payment: OrderPayment | null;
  lines: OrderLine[];
  messages: OrderMessage[];
};

// A message Ordering wrote to its outbox for the order. nextAttemptAtUtc is null once published.
export type OrderMessage = {
  messageId: string;
  messageType: string;
  delivery: "Published" | "Pending" | "Retrying";
  occurredAtUtc: string;
  publishedAtUtc: string | null;
  deliveryAttemptCount: number;
  lastAttemptAtUtc: string | null;
  nextAttemptAtUtc: string | null;
  lastError: string | null;
};

export type FulfilmentCapture = {
  status: "NotRequested" | "Pending" | "Captured" | "Indeterminate" | "NotApplied";
  requestId: string | null;
  requestedAtUtc: string | null;
  providerReference: string | null;
  resolvedAtUtc: string | null;
};

export type FulfilmentLine = {
  orderLineId: string;
  skuCode: string;
  productName: string;
  quantity: number;
  preparedQuantity: number;
  cancelledQuantity: number;
};

export type FulfilmentShipment = {
  shipmentId: string;
  itemQuantity: number;
  createdAtUtc: string;
  dispatchedAtUtc: string | null;
  deliveredAtUtc: string | null;
};

export type FulfilmentCancellation = {
  cancellationId: string;
  outcome: "Accepted" | "Rejected";
  rejectionReason: string | null;
  quantity: number;
  requestedAtUtc: string;
};

export type OrderFulfilment = {
  orderId: string;
  status: "Pending" | "PartiallyPrepared" | "Prepared" | "Cancelled";
  confirmedAtUtc: string;
  paymentId: string;
  capture: FulfilmentCapture;
  lines: FulfilmentLine[];
  shipments: FulfilmentShipment[];
  cancellations: FulfilmentCancellation[];
  actions: FulfilmentAction[];
};

export type FulfilmentActionKind = "Prepare" | "Pack" | "Dispatch" | "Deliver";

export type FulfilmentAction = {
  kind: FulfilmentActionKind;
  shipmentId: string | null;
  enabled: boolean;
  disabledReason: string | null;
};

export type ReturnRefund = {
  status: "Pending" | "Indeterminate" | "Succeeded" | "NotApplied";
  amount: number;
  currency: string;
  providerReference: string | null;
  requestedAtUtc: string;
  updatedAtUtc: string;
};

export type ReturnReceipt = {
  returnReceiptId: string;
  quantity: number;
  receivedAtUtc: string;
  refund: ReturnRefund | null;
};

export type ReturnRequest = {
  returnRequestId: string;
  status: "Authorised" | "PartiallyReceived" | "Received";
  quantity: number;
  requestedAtUtc: string;
  receipts: ReturnReceipt[];
  lines: { orderLineId: string; quantity: number; receivedQuantity: number }[];
};

export type ReturnLine = {
  orderLineId: string;
  deliveredQuantity: number;
  // Authorised but not yet received.
  authorisedReturnQuantity: number;
  returnedQuantity: number;
};

export type ReturnAction = {
  kind: "Authorise" | "Receive";
  orderLineId: string | null;
  returnRequestId: string | null;
  // The most the action can cover: returnable items for Authorise, outstanding items for Receive.
  quantity: number;
  enabled: boolean;
  disabledReason: string | null;
};

export type OrderReturns = {
  orderId: string;
  lines: ReturnLine[];
  requests: ReturnRequest[];
  actions: ReturnAction[];
};

export type OrderListFilter = {
  status?: OrderStatus;
  placementState?: PlacementState;
  orderNumber?: string;
};

export class OperationsApiError extends Error {}

const apiBaseUrl = process.env.SWITCHYARD_API_URL ?? "http://localhost:5000";

// Pages and actions check for a session first, so they can send the operator back to where they
// were. This is the check that nothing can skip.
async function authorization(): Promise<Record<string, string>> {
  const operator = await requireOperator("/orders");

  return operator ? { Authorization: `Bearer ${operator.accessToken}` } : {};
}

async function getJson<T>(path: string): Promise<T | null> {
  const headers = await authorization();
  let response: Response;

  try {
    response = await fetch(new URL(path, apiBaseUrl), { headers, cache: "no-store" });
  } catch {
    throw new OperationsApiError(`Could not reach the Switchyard API at ${apiBaseUrl}.`);
  }

  if (response.status === 404) {
    return null;
  }

  if (response.status === 401) {
    throw new OperationsApiError(
      "The Switchyard API did not accept this sign-in. Sign out and in again. If that does not help, the API and this site are set up for different sign-in providers.",
    );
  }

  if (response.status === 403) {
    throw new OperationsApiError("Your account does not have an operations role. Ask an administrator to assign one.");
  }

  if (!response.ok) {
    throw new OperationsApiError(`The Switchyard API returned ${response.status}.`);
  }

  return (await response.json()) as T;
}

export async function listOrders(filter: OrderListFilter): Promise<OrderSummary[]> {
  const query = new URLSearchParams();

  if (filter.status) {
    query.set("status", filter.status);
  }

  if (filter.placementState) {
    query.set("placementState", filter.placementState);
  }

  if (filter.orderNumber) {
    query.set("orderNumber", filter.orderNumber);
  }

  const suffix = query.size > 0 ? `?${query}` : "";
  const orders = await getJson<OrderSummary[]>(`/api/operations/orders${suffix}`);

  // The API leaves these routes out when it cannot authenticate operators.
  if (orders === null) {
    throw new OperationsApiError(
      "The operations endpoints are not available. The API needs OperationsAuth settings unless it runs in Development.",
    );
  }

  return orders;
}

export function getOrder(orderId: string): Promise<OrderDetail | null> {
  return getJson<OrderDetail>(`/api/operations/orders/${encodeURIComponent(orderId)}`);
}

// Null until Fulfilment has accepted the confirmed order.
export function getOrderFulfilment(orderId: string): Promise<OrderFulfilment | null> {
  return getJson<OrderFulfilment>(`/api/operations/orders/${encodeURIComponent(orderId)}/fulfilment`);
}

// Null until a shipment for the order has been delivered.
export function getOrderReturns(orderId: string): Promise<OrderReturns | null> {
  return getJson<OrderReturns>(`/api/operations/orders/${encodeURIComponent(orderId)}/returns`);
}

const actionPaths: Record<FulfilmentActionKind, (shipmentId: string | null) => string> = {
  Prepare: () => "prepare",
  Pack: () => "shipments",
  Dispatch: (shipmentId) => `shipments/${encodeURIComponent(shipmentId ?? "")}/dispatch`,
  Deliver: (shipmentId) => `shipments/${encodeURIComponent(shipmentId ?? "")}/deliver`,
};

// "rejected" means the API refused the action because the state moved on (another operator, a
// cancellation); the reloaded page shows the current state and reasons. "forbidden" means the
// operator's role can only view.
export type ActionOutcome = "done" | "rejected" | "forbidden";

async function postAction(path: string, body: Record<string, unknown>): Promise<ActionOutcome> {
  const response = await fetch(new URL(path, apiBaseUrl), {
    method: "POST",
    headers: { "Content-Type": "application/json", ...(await authorization()) },
    body: JSON.stringify(body),
    cache: "no-store",
  });

  if (response.ok) {
    return "done";
  }

  if (response.status === 409 || response.status === 404) {
    return "rejected";
  }

  if (response.status === 403) {
    return "forbidden";
  }

  throw new OperationsApiError(`The action failed with status ${response.status}.`);
}

export function runFulfilmentAction(
  orderId: string,
  kind: FulfilmentActionKind,
  shipmentId: string | null,
  actionId: string,
): Promise<ActionOutcome> {
  return postAction(
    `/api/operations/orders/${encodeURIComponent(orderId)}/fulfilment/${actionPaths[kind](shipmentId)}`,
    { actionId },
  );
}

export function authoriseReturn(
  orderId: string,
  orderLineId: string,
  quantity: number,
  actionId: string,
): Promise<ActionOutcome> {
  return postAction(`/api/operations/orders/${encodeURIComponent(orderId)}/returns/requests`, {
    actionId,
    orderLineId,
    quantity,
  });
}

export function receiveReturn(orderId: string, returnRequestId: string, actionId: string): Promise<ActionOutcome> {
  return postAction(
    `/api/operations/orders/${encodeURIComponent(orderId)}/returns/requests/${encodeURIComponent(returnRequestId)}/receipts`,
    { actionId },
  );
}
