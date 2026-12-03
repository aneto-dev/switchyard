"use server";

import { redirect } from "next/navigation";
import { runFulfilmentAction, type FulfilmentActionKind } from "@/lib/operations-api";

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const kinds: FulfilmentActionKind[] = ["Prepare", "Pack", "Dispatch", "Deliver"];

export async function performFulfilmentAction(formData: FormData): Promise<void> {
  const orderId = String(formData.get("orderId") ?? "");
  const actionId = String(formData.get("actionId") ?? "");
  const shipmentId = formData.get("shipmentId") ? String(formData.get("shipmentId")) : null;
  const kind = kinds.find((candidate) => candidate === formData.get("kind"));

  if (!guidPattern.test(orderId) || !guidPattern.test(actionId) || !kind || (shipmentId && !guidPattern.test(shipmentId))) {
    redirect("/orders");
  }

  const outcome = await runFulfilmentAction(orderId, kind, shipmentId, actionId);

  redirect(outcome === "done" ? `/orders/${orderId}` : `/orders/${orderId}?notice=action-rejected`);
}
