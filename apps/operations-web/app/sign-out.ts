"use server";

import { redirect } from "next/navigation";
import { authConfig } from "@/lib/auth/config";
import { signOutUrl } from "@/lib/auth/oidc";
import { endSession } from "@/lib/auth/session";

export async function signOut(): Promise<void> {
  const config = authConfig();

  if (!config) {
    redirect("/orders");
  }

  await endSession(config);
  redirect(await signOutUrl(config));
}
