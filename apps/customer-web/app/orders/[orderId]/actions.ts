"use server";

import { refresh } from "next/cache";
import { redirect } from "next/navigation";
import { cancelOrder, demoSteps, takeDemoStep } from "@/lib/orders-api";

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

export async function submitDemoStep(formData: FormData): Promise<void> {
  const orderId = String(formData.get("orderId") ?? "");
  const requestId = String(formData.get("requestId") ?? "");
  const step = demoSteps.find((candidate) => candidate === formData.get("step"));

  if (!guidPattern.test(orderId) || !guidPattern.test(requestId) || !step) {
    redirect("/orders");
  }

  const result = await takeDemoStep(orderId, requestId, step);

  if (result === "noSession" || result === "notFound") {
    redirect("/orders");
  }

  // The browser ignores the new page when a redirect only adds a fragment, so stay on this address
  // unless it still carries the notice from an earlier action.
  if (result === "taken" && !formData.has("clearNotice")) {
    refresh();
    return;
  }

  redirect(`/orders/${orderId}${result === "taken" ? "" : "?notice=step-rejected"}#behind-the-scenes`);
}
