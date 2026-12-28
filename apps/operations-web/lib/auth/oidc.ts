import * as client from "openid-client";
import type { AuthConfig } from "@/lib/auth/config";
import type { Operator, SignInAttempt } from "@/lib/auth/session";

// The OpenID Connect half of operator sign-in: Authorization Code with PKCE (ADR-0004).

// Stop using a token shortly before it expires, so a request never carries one that just did.
const expiryMarginSeconds = 60;

let discovered: Promise<client.Configuration> | undefined;

function provider(config: AuthConfig): Promise<client.Configuration> {
  discovered ??= client
    .discovery(config.authority, config.clientId, config.clientSecret, undefined, {
      execute: config.authority.protocol === "http:" ? [client.allowInsecureRequests] : [],
    })
    .catch((error: unknown) => {
      // Try again on the next sign-in instead of remembering the failure.
      discovered = undefined;
      throw error;
    });

  return discovered;
}

export async function beginSignIn(config: AuthConfig, returnTo: string): Promise<{ url: URL; attempt: SignInAttempt }> {
  const attempt = {
    state: client.randomState(),
    nonce: client.randomNonce(),
    codeVerifier: client.randomPKCECodeVerifier(),
    returnTo,
  };
  const url = client.buildAuthorizationUrl(await provider(config), {
    redirect_uri: new URL("/auth/callback", config.baseUrl).href,
    scope: `openid profile ${config.apiScope}`,
    state: attempt.state,
    nonce: attempt.nonce,
    code_challenge: await client.calculatePKCECodeChallenge(attempt.codeVerifier),
    code_challenge_method: "S256",
  });

  return { url, attempt };
}

export async function completeSignIn(
  config: AuthConfig,
  attempt: SignInAttempt,
  callback: URLSearchParams,
): Promise<{ operator: Operator; lifetimeSeconds: number }> {
  const url = new URL("/auth/callback", config.baseUrl);
  url.search = callback.toString();

  const tokens = await client.authorizationCodeGrant(await provider(config), url, {
    expectedState: attempt.state,
    expectedNonce: attempt.nonce,
    pkceCodeVerifier: attempt.codeVerifier,
    idTokenExpected: true,
  });
  const lifetimeSeconds = (tokens.expiresIn() ?? 0) - expiryMarginSeconds;

  if (lifetimeSeconds <= 0) {
    throw new Error("The provider's access token has no usable lifetime.");
  }

  const claims = tokens.claims();
  const name = [claims?.name, claims?.preferred_username].find((value) => typeof value === "string" && value !== "");

  return {
    operator: { name: String(name ?? "Operator").slice(0, 100), accessToken: tokens.access_token },
    lifetimeSeconds,
  };
}

// Ends the provider's session too, where it supports that; otherwise the next sign-in would not ask who you are.
export async function signOutUrl(config: AuthConfig): Promise<string> {
  try {
    const configuration = await provider(config);

    if (configuration.serverMetadata().end_session_endpoint) {
      return client.buildEndSessionUrl(configuration, {
        post_logout_redirect_uri: new URL("/sign-in", config.baseUrl).href,
      }).href;
    }
  } catch {
    // The local session is already gone, so signing out here still worked.
  }

  return "/sign-in";
}
