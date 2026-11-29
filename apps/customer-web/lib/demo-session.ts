import { cookies } from "next/headers";

// The demo session token is a bearer credential, so it only ever lives in an httpOnly cookie and
// in server-side requests to the API. Browser JavaScript never sees it (ADR-0004, ADR-0005).

type DemoSession = { token: string; expiresAtUtc: string };

const sessionCookie = "switchyard_demo_session";
const apiBaseUrl = process.env.SWITCHYARD_API_URL ?? "http://localhost:5000";

// Renew a little early so a session never expires between reading the cookie and using it.
const renewalMarginMs = 5 * 60 * 1000;

async function readSession(): Promise<DemoSession | null> {
  const raw = (await cookies()).get(sessionCookie)?.value;

  if (!raw) {
    return null;
  }

  try {
    const parsed = JSON.parse(raw) as Partial<DemoSession>;

    return typeof parsed.token === "string" && typeof parsed.expiresAtUtc === "string"
      ? { token: parsed.token, expiresAtUtc: parsed.expiresAtUtc }
      : null;
  } catch {
    return null;
  }
}

async function startSession(): Promise<DemoSession> {
  const response = await fetch(new URL("/api/demo-sessions", apiBaseUrl), { method: "POST", cache: "no-store" });

  if (!response.ok) {
    throw new Error(`Starting a demo session failed with status ${response.status}.`);
  }

  const session = (await response.json()) as DemoSession;
  const maxAge = Math.max(0, Math.floor((Date.parse(session.expiresAtUtc) - Date.now()) / 1000));

  (await cookies()).set(sessionCookie, JSON.stringify(session), {
    httpOnly: true,
    sameSite: "lax",
    secure: process.env.NODE_ENV === "production",
    path: "/",
    maxAge,
  });

  return session;
}

// Read-only access for server components such as the order pages, which must never start a
// session just because someone looked.
export async function currentDemoSessionToken(): Promise<string | null> {
  const session = await readSession();

  return session && Date.parse(session.expiresAtUtc) > Date.now() ? session.token : null;
}

// Only callable from server actions, where Next.js allows cookies to be written.
export async function ensureDemoSession(options: { forceNew?: boolean } = {}): Promise<string> {
  const current = options.forceNew ? null : await readSession();

  if (current && Date.parse(current.expiresAtUtc) - Date.now() > renewalMarginMs) {
    return current.token;
  }

  return (await startSession()).token;
}
