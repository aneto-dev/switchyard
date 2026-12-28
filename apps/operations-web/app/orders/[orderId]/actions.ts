"use server";

import { redirect } from "next/navigation";
import { requireOperator } from "@/lib/auth/session";
import {
  authoriseReturn,
  receiveReturn,
  runFulfilmentAction,
  type ActionOutcome,
  type FulfilmentActionKind,
} from "@/lib/operations-api";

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

  await requireOperator(`/orders/${orderId}`);
  afterAction(orderId, await runFulfilmentAction(orderId, kind, shipmentId, actionId));
}

function afterAction(orderId: string, outcome: ActionOutcome): never {
  redirect(outcome === "done" ? `/orders/${orderId}` : `/orders/${orderId}?notice=action-${outcome}`);
}

export async function performAuthoriseReturn(formData: FormData): Promise<void> {
  const orderId = String(formData.get("orderId") ?? "");
  const actionId = String(formData.get("actionId") ?? "");
  const orderLineId = String(formData.get("orderLineId") ?? "");
  const quantity = Number(formData.get("quantity"));

  if (![orderId, actionId, orderLineId].every((value) => guidPattern.test(value)) || !Number.isInteger(quantity) || quantity < 1) {
    redirect("/orders");
  }

  await requireOperator(`/orders/${orderId}`);
  afterAction(orderId, await authoriseReturn(orderId, orderLineId, quantity, actionId));
}

export async function performReceiveReturn(formData: FormData): Promise<void> {
  const orderId = String(formData.get("orderId") ?? "");
  const actionId = String(formData.get("actionId") ?? "");
  const returnRequestId = String(formData.get("returnRequestId") ?? "");

  if (![orderId, actionId, returnRequestId].every((value) => guidPattern.test(value))) {
    redirect("/orders");
  }

  await requireOperator(`/orders/${orderId}`);
  afterAction(orderId, await receiveReturn(orderId, returnRequestId, actionId));
}
