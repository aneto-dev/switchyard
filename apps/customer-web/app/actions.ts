"use server";

import { redirect } from "next/navigation";
import { maxQuantityPerSku, readBasket, writeBasket, writeLastOrder } from "@/lib/basket";
import { checkout } from "@/lib/checkout-api";

function readQuantity(formData: FormData): number | null {
  const quantity = Number(formData.get("quantity"));

  return Number.isInteger(quantity) && quantity >= 1 && quantity <= maxQuantityPerSku ? quantity : null;
}

export async function addToBasket(formData: FormData): Promise<void> {
  const skuCode = String(formData.get("skuCode") ?? "").trim();
  const quantity = readQuantity(formData);

  if (!skuCode || quantity === null) {
    redirect("/");
  }

  const { lines } = await readBasket();
  const existing = lines.find((line) => line.skuCode === skuCode);
  const next = existing
    ? lines.map((line) =>
        line.skuCode === skuCode
          ? { ...line, quantity: Math.min(line.quantity + quantity, maxQuantityPerSku) }
          : line,
      )
    : [...lines, { skuCode, quantity }];

  await writeBasket(next);
  redirect("/basket");
}

export async function updateQuantity(formData: FormData): Promise<void> {
  const skuCode = String(formData.get("skuCode") ?? "");
  const quantity = readQuantity(formData);
  const { lines } = await readBasket();

  if (quantity !== null) {
    await writeBasket(lines.map((line) => (line.skuCode === skuCode ? { ...line, quantity } : line)));
  }

  redirect("/basket");
}

export async function removeFromBasket(formData: FormData): Promise<void> {
  const skuCode = String(formData.get("skuCode") ?? "");
  const { lines } = await readBasket();

  await writeBasket(lines.filter((line) => line.skuCode !== skuCode));
  redirect("/basket");
}

export async function placeOrder(): Promise<void> {
  const basket = await readBasket();

  if (basket.lines.length === 0) {
    redirect("/basket");
  }

  const result = await checkout(basket.lines, basket.checkoutKey);

  if (result.kind === "pricesChanged") {
    // A fresh key lets the customer confirm the new prices as a new checkout.
    await writeBasket(basket.lines);
    redirect("/basket?notice=prices-changed");
  }

  if (result.kind === "rejected") {
    // Only a fixed code goes in the URL, so a crafted link cannot put arbitrary text on the page.
    redirect("/basket?notice=rejected");
  }

  await writeBasket([]);
  await writeLastOrder({
    orderId: result.order.orderId,
    orderNumber: result.order.orderNumber,
    totalAmount: result.order.totalAmount,
    currency: result.order.currency,
  });
  redirect("/checkout/complete");
}
