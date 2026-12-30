import type { NextConfig } from "next";

// The Content-Security-Policy needs a new nonce per request, so proxy.ts sets that one.
const securityHeaders = [
  { key: "X-Content-Type-Options", value: "nosniff" },
  // For browsers that ignore the policy's frame-ancestors.
  { key: "X-Frame-Options", value: "DENY" },
  // Order IDs appear in addresses, so other sites never see where a visitor came from.
  { key: "Referrer-Policy", value: "same-origin" },
  { key: "Permissions-Policy", value: "camera=(), geolocation=(), microphone=(), payment=(), usb=()" },
  { key: "Cross-Origin-Opener-Policy", value: "same-origin" },
];

// Browsers ignore this over plain http, so running the built site on localhost still works.
if (process.env.NODE_ENV === "production") {
  securityHeaders.push({ key: "Strict-Transport-Security", value: "max-age=31536000" });
}

const nextConfig: NextConfig = {
  poweredByHeader: false,
  headers: async () => [{ source: "/:path*", headers: securityHeaders }],
};

export default nextConfig;
