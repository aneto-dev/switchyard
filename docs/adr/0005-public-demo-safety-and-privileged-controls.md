# ADR-0005 - Public Demo Safety and Privileged Controls

**Status:** Accepted
**Date:** 2026-09-15

## Context

The portfolio needs a low-friction evaluator experience, but public visitors must not receive general operations or chaos-engineering privileges.

## Decision

Provide a short-lived, capability-limited `DemoSession` for the frictionless public demo.

A DemoSession may:

- create and inspect only its own synthetic demo resources;
- select from a bounded allowlist of named scenarios;
- view a curated diagnostic/business timeline for its own workflow.

It may not:

- enter the general Operations Web;
- search unrelated orders;
- invoke arbitrary failure injection;
- reset global data;
- inspect raw telemetry/messages;
- access another DemoSession.

Generic/deeper failure controls require `DemoController`.

There is no unauthenticated global reset endpoint. Demo data is synthetic and automatically expired/cleaned.

## Consequences

- Part 1's early "open operations view" wording is refined to a curated DemoSession diagnostics view for anonymous evaluators.
- The full Operations Web remains authenticated and role protected.
- Public scenario APIs require rate limiting and cost bounds.
- Demo cleanup becomes observable background work.

## Implementation notes

Added in v0.8 (2026-11). These record how the decision is implemented; the decision itself is unchanged.

- DemoSessions belong to a small Access context with its own `access` schema.
- `POST /api/demo-sessions` issues a random 256-bit token that is valid for 24 hours. Only its SHA-256 hash is stored, so the sessions table cannot be used to impersonate a session.
- The API authenticates `Authorization: DemoSession <token>`. Unknown, tampered and expired tokens all get the same `401`.
- Resources record an owner reference of the form `demo:<session id>`, which names the session rather than the credential. Customer sign-in can later use its own scheme without changing the owning context.
- Customer Web keeps the token in an httpOnly cookie and forwards it server-side, so browser JavaScript never sees it and the API never relies on cookies.
- Session creation is rate limited per client address and checkout per session.
- Idempotency keys are scoped to the owner, so another session reusing a key gets a conflict instead of a replay of someone else's order.
- Expired sessions are rejected immediately, and the Worker deletes them in batches every 15 minutes. Orders and other demo data a session created keep its owner reference and are not cleaned up yet.

Added in v0.9 (2026-12):

- A DemoSession can read a curated timeline of its own order. It shows named steps, statuses and times, never message contents, identifiers or provider details.
- When `DemoOrderSteps:Enabled` is set, a DemoSession can stand in for the warehouse on its own order: pack, dispatch, deliver and receive a return. The server decides which single step is possible, and it runs the same Fulfilment and Returns actions as an operator. This gives no access to the operations API, and requests are rate limited per session.

## Rejected alternatives

- Shared public admin account.
- Public unrestricted operations console.
- Public arbitrary exception/delay controls.
- Manual database cleanup as the normal reset process.
