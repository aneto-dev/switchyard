import type { BasketLine } from "./basket";
import { ensureDemoSession } from "./demo-session";

export type PlacedOrder = {
  orderId: string;
  orderNumber: string;
  status: string;
  totalAmount: number;
  currency: string;
};

export type CheckoutResult =
  | { kind: "placed"; order: PlacedOrder }
  | { kind: "rejected" }
  | { kind: "pricesChanged" };

const apiBaseUrl = process.env.SWITCHYARD_API_URL ?? "http://localhost:5000";

function postCheckout(lines: BasketLine[], checkoutKey: string, sessionToken: string): Promise<Response> {
  return fetch(new URL("/api/checkout", apiBaseUrl), {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      "Idempotency-Key": checkoutKey,
      Authorization: `DemoSession ${sessionToken}`,
    },
    body: JSON.stringify({ lines }),
    cache: "no-store",
  });
}

// Must run inside a server action, because it may start a demo session and set its cookie.
export async function checkout(lines: BasketLine[], checkoutKey: string): Promise<CheckoutResult> {
  let response = await postCheckout(lines, checkoutKey, await ensureDemoSession());

  // The stored session was rejected (expired or removed): start a fresh one and try once more.
  if (response.status === 401) {
    response = await postCheckout(lines, checkoutKey, await ensureDemoSession({ forceNew: true }));
  }

  if (response.ok) {
    return { kind: "placed", order: (await response.json()) as PlacedOrder };
  }

  if (response.status === 409) {
    return { kind: "pricesChanged" };
  }

  if (response.status === 400) {
    return { kind: "rejected" };
  }

  throw new Error(`Checkout failed with status ${response.status}.`);
}
