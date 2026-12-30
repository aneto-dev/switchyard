import assert from "node:assert/strict";
import { spawn, type ChildProcess } from "node:child_process";
import { createHash, randomBytes } from "node:crypto";
import { once } from "node:events";
import { createServer, type IncomingMessage, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { after, before, beforeEach, test } from "node:test";
import { fileURLToPath } from "node:url";
import { exportJWK, generateKeyPair, SignJWT } from "jose";

// Runs the built site against a stand-in provider and API, so run `npm run build` first.

const clientId = "operations-web";
const clientSecret = "test-client-secret";
const accessToken = "test-access-token";
const orderId = "7d3c2a52-97cb-4c7f-9f0c-6f1e0f0a3b11";
const appDirectory = fileURLToPath(new URL("..", import.meta.url));

let site: string;
let providerUrl: string;
let server: ChildProcess;
let provider: Server;
let api: Server;
let environment: Record<string, string>;

const issued = new Map<string, URLSearchParams>();
let tokenLifetime = 3600;
let apiStatus = 200;
let apiCalls: { path: string; authorization: string | undefined }[] = [];

before(async () => {
  provider = await startProvider();
  providerUrl = origin(provider);
  api = await listen((request, respond) => {
    apiCalls.push({ path: request.url ?? "", authorization: request.headers.authorization });
    respond(apiStatus, []);
  });

  const port = await freePort();
  site = `http://localhost:${port}`;
  environment = {
    PORT: String(port),
    SWITCHYARD_API_URL: origin(api),
    SWITCHYARD_OPERATIONS_URL: site,
    SWITCHYARD_OPERATIONS_AUTHORITY: providerUrl,
    SWITCHYARD_OPERATIONS_CLIENT_ID: clientId,
    SWITCHYARD_OPERATIONS_CLIENT_SECRET: clientSecret,
    SWITCHYARD_OPERATIONS_API_SCOPE: "api://switchyard/operations",
    SWITCHYARD_OPERATIONS_SESSION_KEY: randomBytes(32).toString("base64"),
  };
  server = startSite(environment);
  await ready(`${site}/sign-in`);
});

after(() => {
  server?.kill();
  provider?.close();
  api?.close();
});

beforeEach(() => {
  apiCalls = [];
  apiStatus = 200;
  tokenLifetime = 3600;
});

test("signing in returns to the page asked for and sends the operator's token to the API", async () => {
  const browser = new Browser();

  const signedOut = await browser.get("/orders?status=Pending");
  assert.equal(signedOut.status, 307);
  assert.equal(signedOut.headers.get("location"), "/sign-in?returnTo=%2Forders%3Fstatus%3DPending");
  assert.equal(apiCalls.length, 0);

  const finished = await browser.signIn("/orders?status=Pending");
  assert.equal(finished.headers.get("location"), `${site}/orders?status=Pending`);

  const orders = await browser.get("/orders?status=Pending");
  const html = await orders.text();
  assert.equal(orders.status, 200);
  assert.match(html, /Olive Operator/);
  assert.deepEqual(apiCalls, [
    { path: "/api/operations/orders?status=Pending", authorization: `Bearer ${accessToken}` },
  ]);

  // The browser holds the session but can never read the token.
  const cookie = finished.headers.getSetCookie().find((value) => value.startsWith("switchyard_operations_session="));
  assert.match(cookie ?? "", /HttpOnly/i);
  assert.match(cookie ?? "", /SameSite=lax/i);
  assert.ok(!cookie?.includes(accessToken));
  assert.ok(!html.includes(accessToken));
});

test("a callback this browser did not start is refused", async () => {
  const victim = new Browser();
  const attacker = new Browser();
  const callback = await attacker.approve("/orders");

  // Once with no sign-in in progress, and once with a different one.
  for (const start of [false, true]) {
    if (start) {
      await victim.get("/auth/sign-in");
    }

    const response = await victim.get(callback);
    assert.match(response.headers.get("location") ?? "", /\/sign-in\?.*error=failed/);
    assert.equal(victim.cookies.get("switchyard_operations_session"), undefined);
  }
});

test("a sign-in cannot be replayed", async () => {
  const browser = new Browser();
  const callback = await browser.approve("/orders");
  const attempt = new Map(browser.cookies);

  assert.equal((await browser.get(callback)).headers.get("location"), `${site}/orders`);

  const replay = new Browser(attempt);
  assert.match((await replay.get(callback)).headers.get("location") ?? "", /error=failed/);
});

test("sign-in only returns to this site's orders pages", async () => {
  for (const returnTo of ["https://evil.test/orders", "//evil.test/orders", "/\\evil.test/orders", "/auth/sign-in", "/ordersx"]) {
    const finished = await new Browser().signIn(returnTo);
    assert.equal(finished.headers.get("location"), `${site}/orders`, returnTo);
  }
});

test("an altered or borrowed cookie is not a session", async () => {
  const browser = new Browser();
  await browser.approve("/orders");
  const attempt = browser.cookies.get("switchyard_operations_sign-in") ?? "";
  await browser.signIn("/orders");
  const session = browser.cookies.get("switchyard_operations_session") ?? "";
  const middle = Math.floor(session.length / 2);
  const altered = session.slice(0, middle) + (session[middle] === "A" ? "B" : "A") + session.slice(middle + 1);

  assert.notEqual(attempt, "");

  for (const value of [altered, attempt, "nonsense"]) {
    const response = await new Browser(new Map([["switchyard_operations_session", value]])).get("/orders");
    assert.equal(response.status, 307);
  }

  assert.equal(apiCalls.length, 0);
});

test("a token that is about to expire does not start a session", async () => {
  tokenLifetime = 30;

  assert.match((await new Browser().signIn("/orders")).headers.get("location") ?? "", /error=failed/);
});

test("signing out ends both sessions, and another site cannot trigger it", async () => {
  const browser = new Browser();
  await browser.signIn("/orders");

  const html = await (await browser.get("/orders")).text();
  const action = /name="(\$ACTION_ID_[0-9a-f]+)"/.exec(html)?.[1];
  assert.ok(action);

  const post = (from: string) => {
    const body = new FormData();
    body.set(action, "");

    return browser.get("/orders", { method: "POST", body, headers: { origin: from } });
  };

  await post("https://evil.test");
  assert.equal((await browser.get("/orders")).status, 200);

  const signedOut = await post(site);
  const location = new URL(signedOut.headers.get("location") ?? "", site);
  assert.equal(location.origin + location.pathname, `${providerUrl}/logout`);
  assert.equal(location.searchParams.get("post_logout_redirect_uri"), `${site}/sign-in`);
  assert.equal((await browser.get("/orders")).status, 307);
});

test("the API's refusals are explained on both pages", async () => {
  const browser = new Browser();
  await browser.signIn("/orders");

  for (const path of ["/orders", `/orders/${orderId}`]) {
    apiStatus = 401;
    assert.match(await (await browser.get(path)).text(), /did not accept this sign-in/);
    apiStatus = 403;
    assert.match(await (await browser.get(path)).text(), /does not have an operations role/);
  }
});

test("pages carry the security headers and allow forms to reach only this site and the provider", async () => {
  const browser = new Browser();
  await browser.signIn("/orders");
  const nonces = new Set<string>();

  for (const response of [await browser.get("/orders"), await new Browser().get("/sign-in")]) {
    const policy = response.headers.get("content-security-policy") ?? "";
    const nonce = /script-src [^;]*'nonce-([^']+)'/.exec(policy)?.[1];
    assert.ok(nonce);
    nonces.add(nonce);

    assert.doesNotMatch(policy, /unsafe-inline|unsafe-eval/);
    assert.match(policy, /frame-ancestors 'none'/);
    assert.ok(policy.includes(`form-action 'self' ${providerUrl};`));
    assert.equal(response.headers.get("x-frame-options"), "DENY");
    assert.equal(response.headers.get("x-content-type-options"), "nosniff");
    assert.equal(response.headers.get("referrer-policy"), "same-origin");

    const scripts = (await response.text()).match(/<script\b[^>]*>/gi) ?? [];
    assert.ok(scripts.length > 0);
    assert.ok(scripts.every((script) => script.includes(`nonce="${nonce}"`)));
  }

  assert.equal(nonces.size, 2);
});

test("a production server refuses to start without complete, secure settings", async () => {
  const signInSettings = Object.keys(environment).filter((name) => name.startsWith("SWITCHYARD_OPERATIONS_"));
  const none = Object.fromEntries(signInSettings.map((name) => [name, ""]));
  const attempts: [Record<string, string>, RegExp][] = [
    [none, /needs these settings/],
    [{ SWITCHYARD_OPERATIONS_CLIENT_SECRET: "" }, /SWITCHYARD_OPERATIONS_CLIENT_SECRET/],
    [{ SWITCHYARD_OPERATIONS_AUTHORITY: "http://login.example.com" }, /must be an https URL/],
    [{ SWITCHYARD_OPERATIONS_SESSION_KEY: "c2hvcnQ=" }, /32 random bytes/],
  ];

  await Promise.all(
    attempts.map(async ([change, expected]) => {
      const port = String(await freePort());
      const child = startSite({ ...environment, ...change, PORT: port });
      let output = "";
      child.stdout?.on("data", (chunk) => (output += chunk));
      child.stderr?.on("data", (chunk) => (output += chunk));
      const timer = setTimeout(() => child.kill("SIGKILL"), 20_000);
      const [code] = await once(child, "exit");
      clearTimeout(timer);

      assert.match(output, expected);
      assert.ok(code, `expected a failing exit code, got ${code}`);
    }),
  );
});

// Keeps cookies like a browser and never follows redirects, so each step can be checked.
class Browser {
  readonly cookies: Map<string, string>;

  constructor(cookies = new Map<string, string>()) {
    this.cookies = cookies;
  }

  async get(path: string, init: RequestInit = {}): Promise<Response> {
    const headers = new Headers(init.headers);
    headers.set("cookie", [...this.cookies].map(([name, value]) => `${name}=${value}`).join("; "));
    const response = await fetch(new URL(path, site), { ...init, headers, redirect: "manual" });

    for (const cookie of response.headers.getSetCookie()) {
      const [, name, value] = /^([^=]+)=([^;]*)/.exec(cookie) ?? [];

      if (value) {
        this.cookies.set(name, value);
      } else {
        this.cookies.delete(name);
      }
    }

    return response;
  }

  // Up to the provider's redirect back, without following it.
  async approve(returnTo: string): Promise<string> {
    const started = await this.get(`/auth/sign-in?${new URLSearchParams({ returnTo })}`);
    const approved = await fetch(started.headers.get("location") ?? "", { redirect: "manual" });

    return approved.headers.get("location") ?? "";
  }

  async signIn(returnTo: string): Promise<Response> {
    return this.get(await this.approve(returnTo));
  }
}

// Just enough of an OpenID Connect provider, and strict about what a real one checks.
async function startProvider(): Promise<Server> {
  const { publicKey, privateKey } = await generateKeyPair("RS256");
  const jwk = { ...(await exportJWK(publicKey)), kid: "test", alg: "RS256", use: "sig" };

  return listen(async (request, respond) => {
    const issuer = `http://${request.headers.host}`;
    const url = new URL(request.url ?? "/", issuer);

    if (url.pathname === "/.well-known/openid-configuration") {
      return respond(200, {
        issuer,
        authorization_endpoint: `${issuer}/authorize`,
        token_endpoint: `${issuer}/token`,
        jwks_uri: `${issuer}/keys`,
        end_session_endpoint: `${issuer}/logout`,
        response_types_supported: ["code"],
        subject_types_supported: ["public"],
        id_token_signing_alg_values_supported: ["RS256"],
      });
    }

    if (url.pathname === "/keys") {
      return respond(200, { keys: [jwk] });
    }

    if (url.pathname === "/authorize") {
      const query = url.searchParams;
      const valid =
        query.get("client_id") === clientId &&
        query.get("redirect_uri") === `${site}/auth/callback` &&
        query.get("response_type") === "code" &&
        query.get("code_challenge_method") === "S256" &&
        query.get("scope") === "openid profile api://switchyard/operations";

      if (!valid) {
        return respond(400, { error: "invalid_request" });
      }

      const code = randomBytes(8).toString("hex");
      issued.set(code, query);

      return respond(302, "", {
        location: `${site}/auth/callback?${new URLSearchParams({ code, state: query.get("state") ?? "" })}`,
      });
    }

    if (url.pathname === "/token") {
      const form = new URLSearchParams(await body(request));
      const query = issued.get(form.get("code") ?? "");
      issued.delete(form.get("code") ?? "");
      const challenge = createHash("sha256").update(form.get("code_verifier") ?? "").digest("base64url");

      if (!query || form.get("client_secret") !== clientSecret || challenge !== query.get("code_challenge")) {
        return respond(400, { error: "invalid_grant" });
      }

      const idToken = await new SignJWT({ name: "Olive Operator", nonce: query.get("nonce") })
        .setProtectedHeader({ alg: "RS256", kid: "test" })
        .setIssuer(issuer)
        .setAudience(clientId)
        .setSubject("operator-1")
        .setIssuedAt()
        .setExpirationTime("5m")
        .sign(privateKey);

      return respond(200, {
        access_token: accessToken,
        token_type: "Bearer",
        expires_in: tokenLifetime,
        id_token: idToken,
      });
    }

    return respond(404, {});
  });
}

type Respond = (status: number, content: unknown, headers?: Record<string, string>) => void;

async function listen(handle: (request: IncomingMessage, respond: Respond) => unknown): Promise<Server> {
  const listener = createServer((request, response) => {
    void handle(request, (status, content, headers) => {
      response.writeHead(status, { "content-type": "application/json", ...headers });
      response.end(JSON.stringify(content));
    });
  });
  listener.listen(0, "127.0.0.1");
  await once(listener, "listening");

  return listener;
}

function origin(listener: Server): string {
  return `http://127.0.0.1:${(listener.address() as AddressInfo).port}`;
}

async function freePort(): Promise<number> {
  const listener = await listen(() => undefined);
  const { port } = listener.address() as AddressInfo;
  listener.close();
  await once(listener, "close");

  return port;
}

async function body(request: IncomingMessage): Promise<string> {
  let content = "";

  for await (const chunk of request) {
    content += chunk;
  }

  return content;
}

function startSite(settings: Record<string, string>): ChildProcess {
  const next = fileURLToPath(import.meta.resolve("next/dist/bin/next"));

  return spawn(process.execPath, [next, "start"], {
    cwd: appDirectory,
    env: { ...process.env, NODE_ENV: "production", ...settings },
    stdio: ["ignore", "pipe", "pipe"],
  });
}

async function ready(url: string): Promise<void> {
  for (let attempt = 0; attempt < 100; attempt += 1) {
    try {
      await fetch(url, { redirect: "manual" });
      return;
    } catch {
      await new Promise((resolve) => setTimeout(resolve, 100));
    }
  }

  throw new Error(`${url} did not start.`);
}
