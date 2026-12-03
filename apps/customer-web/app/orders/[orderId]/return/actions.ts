"use server";

import { redirect } from "next/navigation";
import { requestReturn } from "@/lib/orders-api";

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const quantityField = "quantity:";

export async function submitReturnRequest(formData: FormData): Promise<void> {
  const orderId = String(formData.get("orderId") ?? "");
  const requestId = String(formData.get("requestId") ?? "");

  if (!guidPattern.test(orderId) || !guidPattern.test(requestId)) {
    redirect("/orders");
  }

  const lines = [...formData.entries()]
    .filter(([name]) => name.startsWith(quantityField))
    .map(([name, value]) => ({ orderLineId: name.slice(quantityField.length), quantity: Number(value) }))
    .filter((line) => guidPattern.test(line.orderLineId) && Number.isInteger(line.quantity) && line.quantity > 0);

  if (lines.length === 0) {
    redirect(`/orders/${orderId}/return?error=nothing-selected`);
  }

  const result = await requestReturn(orderId, requestId, lines);

  if (result === "noSession" || result === "notFound") {
    redirect("/orders");
  }

  redirect(`/orders/${orderId}?notice=${result === "requested" ? "return-requested" : "return-rejected"}`);
}
