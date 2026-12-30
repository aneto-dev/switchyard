import { NextResponse, type NextRequest } from "next/server";

// Only scripts and styles carrying this response's nonce may run, so injected markup cannot.
// Next.js reads the nonce from the request's policy header and adds it to its own tags.
export function proxy(request: NextRequest): NextResponse {
  const nonce = crypto.randomUUID();
  const authority = process.env.SWITCHYARD_OPERATIONS_AUTHORITY;
  const development = process.env.NODE_ENV === "development";
  const policy = [
    "default-src 'self'",
    // React's development build uses eval, and its tools add inline styles.
    `script-src 'self' 'nonce-${nonce}' 'strict-dynamic'${development ? " 'unsafe-eval'" : ""}`,
    `style-src 'self' ${development ? "'unsafe-inline'" : `'nonce-${nonce}'`}`,
    "img-src 'self' data:",
    "object-src 'none'",
    "base-uri 'none'",
    // Signing out submits a form that ends at the identity provider, and browsers check each redirect.
    `form-action 'self'${authority ? ` ${new URL(authority).origin}` : ""}`,
    "frame-ancestors 'none'",
  ].join("; ");

  const headers = new Headers(request.headers);
  headers.set("Content-Security-Policy", policy);

  const response = NextResponse.next({ request: { headers } });
  response.headers.set("Content-Security-Policy", policy);

  return response;
}

export const config = { matcher: "/((?!_next/static/).*)" };
