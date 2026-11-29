import { cookies } from "next/headers";

// The basket holds only SKUs and quantities; prices are always read fresh from the catalogue.
// The checkout key changes whenever the basket does, so retrying "Place order" replays the
// same order while a changed basket is always a new checkout.

export type BasketLine = { skuCode: string; quantity: number };

export type Basket = { lines: BasketLine[]; checkoutKey: string };

export const maxQuantityPerSku = 10;

const basketCookie = "switchyard_basket";
const lastOrderCookie = "switchyard_last_order";

export type LastOrder = { orderId: string; orderNumber: string; totalAmount: number; currency: string };

function emptyBasket(): Basket {
  return { lines: [], checkoutKey: crypto.randomUUID() };
}

function isBasket(value: unknown): value is Basket {
  if (typeof value !== "object" || value === null) {
    return false;
  }

  const candidate = value as Partial<Basket>;

  return (
    typeof candidate.checkoutKey === "string" &&
    Array.isArray(candidate.lines) &&
    candidate.lines.every(
      (line) =>
        typeof line?.skuCode === "string" &&
        Number.isInteger(line.quantity) &&
        line.quantity >= 1 &&
        line.quantity <= maxQuantityPerSku,
    )
  );
}

export async function readBasket(): Promise<Basket> {
  const raw = (await cookies()).get(basketCookie)?.value;

  if (!raw) {
    return emptyBasket();
  }

  try {
    const parsed: unknown = JSON.parse(raw);
    return isBasket(parsed) ? parsed : emptyBasket();
  } catch {
    return emptyBasket();
  }
}

// Only callable from server actions, where Next.js allows cookies to be written.
export async function writeBasket(lines: BasketLine[]): Promise<void> {
  const store = await cookies();

  if (lines.length === 0) {
    store.delete(basketCookie);
    return;
  }

  const basket: Basket = { lines, checkoutKey: crypto.randomUUID() };

  store.set(basketCookie, JSON.stringify(basket), {
    httpOnly: true,
    sameSite: "lax",
    secure: process.env.NODE_ENV === "production",
    path: "/",
    maxAge: 60 * 60 * 24 * 7,
  });
}

export async function writeLastOrder(order: LastOrder): Promise<void> {
  (await cookies()).set(lastOrderCookie, JSON.stringify(order), {
    httpOnly: true,
    sameSite: "lax",
    secure: process.env.NODE_ENV === "production",
    path: "/checkout/complete",
    maxAge: 60 * 30,
  });
}

export async function readLastOrder(): Promise<LastOrder | null> {
  const raw = (await cookies()).get(lastOrderCookie)?.value;

  if (!raw) {
    return null;
  }

  try {
    const parsed = JSON.parse(raw) as Partial<LastOrder>;

    return typeof parsed.orderId === "string" &&
      typeof parsed.orderNumber === "string" &&
      typeof parsed.totalAmount === "number" &&
      typeof parsed.currency === "string"
      ? (parsed as LastOrder)
      : null;
  } catch {
    return null;
  }
}
