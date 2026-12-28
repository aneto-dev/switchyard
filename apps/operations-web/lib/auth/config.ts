// Operator sign-in settings (ADR-0004). Read when needed rather than on import, because `next build`
// runs without them.

export type AuthConfig = {
  // Where browsers reach this site. Used instead of the Host header, which the caller controls.
  baseUrl: URL;
  authority: URL;
  clientId: string;
  clientSecret: string;
  // The operations API permission to ask the provider for.
  apiScope: string;
  sessionKey: Uint8Array;
};

const settings = {
  baseUrl: "SWITCHYARD_OPERATIONS_URL",
  authority: "SWITCHYARD_OPERATIONS_AUTHORITY",
  clientId: "SWITCHYARD_OPERATIONS_CLIENT_ID",
  clientSecret: "SWITCHYARD_OPERATIONS_CLIENT_SECRET",
  apiScope: "SWITCHYARD_OPERATIONS_API_SCOPE",
  sessionKey: "SWITCHYARD_OPERATIONS_SESSION_KEY",
} as const;

// Null means there is no sign-in, which only a development server allows.
export function authConfig(): AuthConfig | null {
  const missing = Object.values(settings).filter((name) => !process.env[name]);

  if (missing.length === Object.keys(settings).length && process.env.NODE_ENV !== "production") {
    return null;
  }

  if (missing.length > 0) {
    throw new Error(`Operator sign-in needs these settings: ${missing.join(", ")}.`);
  }

  const read = (name: keyof typeof settings) => process.env[settings[name]] as string;
  const baseUrl = secureUrl(settings.baseUrl, read("baseUrl"));
  const sessionKey = Buffer.from(read("sessionKey"), "base64");

  if (baseUrl.href !== `${baseUrl.origin}/`) {
    throw new Error(`${settings.baseUrl} must not have a path.`);
  }

  if (sessionKey.length !== 32) {
    throw new Error(`${settings.sessionKey} must be 32 random bytes in base64.`);
  }

  return {
    baseUrl,
    authority: secureUrl(settings.authority, read("authority")),
    clientId: read("clientId"),
    clientSecret: read("clientSecret"),
    apiScope: read("apiScope"),
    sessionKey: new Uint8Array(sessionKey),
  };
}

// Plain http is only for something running on this machine.
function secureUrl(name: string, value: string): URL {
  const url = URL.canParse(value) ? new URL(value) : null;

  if (url?.protocol === "https:" || (url?.protocol === "http:" && ["localhost", "127.0.0.1"].includes(url.hostname))) {
    return url;
  }

  throw new Error(`${name} must be an https URL.`);
}
