import { EncryptJWT, jwtDecrypt, type JWTPayload } from "jose";
import { cookies } from "next/headers";
import { redirect } from "next/navigation";
import { authConfig, type AuthConfig } from "@/lib/auth/config";

// The operator's session is an encrypted, HttpOnly cookie, so browser JavaScript can neither read
// nor change it and this site needs no session store. It lasts as long as the access token inside
// it. There is no refresh token: signing in again is quick while the provider's session lasts, and
// a removed role stops working within one token lifetime.

export type Operator = { name: string; accessToken: string };

export type SignInAttempt = { state: string; nonce: string; codeVerifier: string; returnTo: string };

const signInLifetimeSeconds = 10 * 60;

// Browsers drop larger cookies without saying so.
const maxCookieBytes = 4096;

export function signInRequired(): boolean {
  return authConfig() !== null;
}

export async function currentOperator(): Promise<Operator | null> {
  // First, so that `next build` treats every page as dynamic before it looks for settings.
  const jar = await cookies();
  const config = authConfig();

  if (!config) {
    return null;
  }

  const claims = await unseal(config, "session", jar.get(cookieName(config, "session"))?.value);

  return claims ? { name: String(claims.name), accessToken: String(claims.accessToken) } : null;
}

// Null only when this site runs without sign-in. Otherwise a missing session goes to the sign-in page.
export async function requireOperator(returnTo: string): Promise<Operator | null> {
  const operator = await currentOperator();

  if (!operator && signInRequired()) {
    redirect(`/sign-in?${new URLSearchParams({ returnTo })}`);
  }

  return operator;
}

export async function startSession(config: AuthConfig, operator: Operator, lifetimeSeconds: number): Promise<void> {
  await store(config, "session", operator, lifetimeSeconds);
}

export async function endSession(config: AuthConfig): Promise<void> {
  await remove(config, "session");
}

export async function startSignInAttempt(config: AuthConfig, attempt: SignInAttempt): Promise<void> {
  await store(config, "sign-in", attempt, signInLifetimeSeconds);
}

// Each attempt can be used once.
export async function takeSignInAttempt(config: AuthConfig): Promise<SignInAttempt | null> {
  const value = (await cookies()).get(cookieName(config, "sign-in"))?.value;
  await remove(config, "sign-in");

  return (await unseal(config, "sign-in", value)) as SignInAttempt | null;
}

type Purpose = "session" | "sign-in";

// The __Host- prefix makes browsers refuse the cookie from a sibling subdomain, but needs https.
function cookieName(config: AuthConfig, purpose: Purpose): string {
  const name = `switchyard_operations_${purpose}`;

  return isSecure(config) ? `__Host-${name}` : name;
}

function isSecure(config: AuthConfig): boolean {
  return config.baseUrl.protocol === "https:";
}

// Lax rather than Strict: the provider's redirect back here is a cross-site navigation. Lax still
// keeps both cookies off cross-site posts.
function cookieOptions(config: AuthConfig) {
  return { httpOnly: true, sameSite: "lax", secure: isSecure(config), path: "/" } as const;
}

async function store(config: AuthConfig, purpose: Purpose, claims: JWTPayload, lifetimeSeconds: number): Promise<void> {
  const value = await new EncryptJWT(claims)
    .setProtectedHeader({ alg: "dir", enc: "A256GCM" })
    .setAudience(purpose)
    .setExpirationTime(Math.floor(Date.now() / 1000) + lifetimeSeconds)
    .encrypt(config.sessionKey);
  const name = cookieName(config, purpose);

  if (name.length + value.length > maxCookieBytes) {
    throw new Error("The provider's access token is too large for the session cookie.");
  }

  (await cookies()).set(name, value, { ...cookieOptions(config), maxAge: lifetimeSeconds });
}

async function remove(config: AuthConfig, purpose: Purpose): Promise<void> {
  (await cookies()).set(cookieName(config, purpose), "", { ...cookieOptions(config), maxAge: 0 });
}

// The audience stops one kind of cookie being used as the other. Anything expired, altered or
// encrypted with another key counts as absent.
async function unseal(config: AuthConfig, purpose: Purpose, value: string | undefined): Promise<JWTPayload | null> {
  if (!value) {
    return null;
  }

  try {
    const { payload } = await jwtDecrypt(value, config.sessionKey, {
      audience: purpose,
      keyManagementAlgorithms: ["dir"],
      contentEncryptionAlgorithms: ["A256GCM"],
      requiredClaims: ["exp"],
    });

    return payload;
  } catch {
    return null;
  }
}
