import { NextResponse, type NextRequest } from "next/server";
import { authConfig } from "@/lib/auth/config";
import { beginSignIn } from "@/lib/auth/oidc";
import { safeReturnTo } from "@/lib/auth/return-to";
import { startSignInAttempt } from "@/lib/auth/session";
import { signInFailed } from "@/app/auth/sign-in-failed";

export async function GET(request: NextRequest): Promise<Response> {
  const config = authConfig();

  if (!config) {
    return new Response(null, { status: 404 });
  }

  const returnTo = safeReturnTo(request.nextUrl.searchParams.get("returnTo"));

  try {
    const { url, attempt } = await beginSignIn(config, returnTo);
    await startSignInAttempt(config, attempt);

    return NextResponse.redirect(url);
  } catch (error) {
    return signInFailed(config, returnTo, error);
  }
}
