"use server";

import { redirect } from "next/navigation";
import { cancelOrder } from "@/lib/orders-api";

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export async function submitCancellation(formData: FormData): Promise<void> {
  const orderId = String(formData.get("orderId") ?? "");
  const requestId = String(formData.get("requestId") ?? "");

  if (!guidPattern.test(orderId) || !guidPattern.test(requestId)) {
    redirect("/orders");
  }

  const result = await cancelOrder(orderId, requestId);

  if (result === "noSession" || result === "notFound") {
    redirect("/orders");
  }

  redirect(`/orders/${orderId}?notice=${result === "cancelled" ? "cancelled" : "cancel-rejected"}`);
}
