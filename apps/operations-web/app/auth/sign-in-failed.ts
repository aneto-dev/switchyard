import { NextResponse } from "next/server";
import type { AuthConfig } from "@/lib/auth/config";

// The operator gets a plain "try again". The log gets the library's own message and code, never the
// error object, which can hold the provider's whole response.
export function signInFailed(config: AuthConfig, returnTo: string, error: unknown): Response {
  const reason = error instanceof Error ? error.message : "Unknown error";
  const code = error instanceof Error && "code" in error ? ` (${String(error.code)})` : "";
  console.error(`Operator sign-in failed: ${reason}${code}`);

  const url = new URL("/sign-in", config.baseUrl);
  url.search = new URLSearchParams({ returnTo, error: "failed" }).toString();

  return NextResponse.redirect(url);
}
