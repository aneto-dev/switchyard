import type { BasketLine } from "./basket";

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

export async function checkout(lines: BasketLine[], checkoutKey: string): Promise<CheckoutResult> {
  const response = await fetch(new URL("/api/checkout", apiBaseUrl), {
    method: "POST",
    headers: { "Content-Type": "application/json", "Idempotency-Key": checkoutKey },
    body: JSON.stringify({ lines }),
    cache: "no-store",
  });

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
