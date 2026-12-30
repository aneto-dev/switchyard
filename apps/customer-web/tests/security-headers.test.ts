import assert from "node:assert/strict";
import { spawn, type ChildProcess } from "node:child_process";
import { once } from "node:events";
import { createServer } from "node:http";
import type { AddressInfo } from "node:net";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";

// Runs the built site, so run `npm run build` first. No API is needed: the shop page says it is
// unavailable, which has the same headers and scripts.

let site: string;
let server: ChildProcess;

before(async () => {
  const listener = createServer().listen(0, "127.0.0.1");
  await once(listener, "listening");
  const { port } = listener.address() as AddressInfo;
  listener.close();
  await once(listener, "close");

  site = `http://localhost:${port}`;
  server = spawn(process.execPath, [fileURLToPath(import.meta.resolve("next/dist/bin/next")), "start"], {
    cwd: fileURLToPath(new URL("..", import.meta.url)),
    env: { ...process.env, NODE_ENV: "production", PORT: String(port), SWITCHYARD_API_URL: "http://127.0.0.1:9" },
    stdio: "ignore",
  });

  for (let attempt = 0; attempt < 100; attempt += 1) {
    try {
      await fetch(site);
      return;
    } catch {
      await new Promise((resolve) => setTimeout(resolve, 100));
    }
  }

  throw new Error(`${site} did not start.`);
});

after(() => {
  server?.kill();
});

test("every page carries the security headers, including one that does not exist", async () => {
  for (const path of ["/", "/basket", "/orders", "/nothing-here"]) {
    const { headers } = await fetch(new URL(path, site));

    assert.equal(headers.get("x-content-type-options"), "nosniff", path);
    assert.equal(headers.get("x-frame-options"), "DENY", path);
    assert.equal(headers.get("referrer-policy"), "same-origin", path);
    assert.match(headers.get("strict-transport-security") ?? "", /max-age=\d{8}/, path);
    assert.match(headers.get("content-security-policy") ?? "", /frame-ancestors 'none'/, path);
    assert.equal(headers.get("x-powered-by"), null, path);
  }
});

test("only scripts with this response's nonce may run", async () => {
  const nonces = new Set<string>();

  for (const path of ["/", "/", "/basket", "/nothing-here"]) {
    const response = await fetch(new URL(path, site));
    const policy = response.headers.get("content-security-policy") ?? "";
    const nonce = /script-src [^;]*'nonce-([^']+)'/.exec(policy)?.[1];
    assert.ok(nonce);
    nonces.add(nonce);

    assert.doesNotMatch(policy, /unsafe-inline|unsafe-eval/);

    const scripts = (await response.text()).match(/<script\b[^>]*>/gi) ?? [];
    assert.ok(scripts.length > 0);
    assert.ok(scripts.every((script) => script.includes(`nonce="${nonce}"`)), path);
  }

  assert.equal(nonces.size, 4);
});
