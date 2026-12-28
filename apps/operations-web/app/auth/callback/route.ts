import { NextResponse, type NextRequest } from "next/server";
import { authConfig } from "@/lib/auth/config";
import { completeSignIn } from "@/lib/auth/oidc";
import { startSession, takeSignInAttempt } from "@/lib/auth/session";
import { signInFailed } from "@/app/auth/sign-in-failed";

export async function GET(request: NextRequest): Promise<Response> {
  const config = authConfig();

  if (!config) {
    return new Response(null, { status: 404 });
  }

  const attempt = await takeSignInAttempt(config);

  // No attempt in this browser: it expired, was already used, or someone else started it.
  if (!attempt) {
    return signInFailed(config, "/orders", new Error("There is no sign-in in progress."));
  }

  try {
    const { operator, lifetimeSeconds } = await completeSignIn(config, attempt, request.nextUrl.searchParams);
    await startSession(config, operator, lifetimeSeconds);

    return NextResponse.redirect(new URL(attempt.returnTo, config.baseUrl));
  } catch (error) {
    return signInFailed(config, attempt.returnTo, error);
  }
}
