# ADR-0004 - Identity, Sessions and Authorization

**Status:** Accepted
**Date:** 2026-09-15

## Context

Switchyard has customer and operations experiences with materially different trust and privilege boundaries. Building a custom credential store would add risk without portfolio value.

## Decision

Use Microsoft Entra External ID as the initial delegated identity provider.

Browser authentication uses OIDC/OAuth 2.0 Authorization Code with PKCE and a BFF/session-cookie model.

Customer and Operations Web use separate logical application boundaries.

Customer authorization requires authenticated identity plus object ownership plus domain state.

Initial operations roles are:

- `OperationsReader`;
- `OperationsAgent`;
- `DemoController`;
- `PlatformAdmin`.

Operations mutations use explicit intent commands rather than generic status patching.

Public resource identifiers are opaque/non-sequential but are never treated as authorization secrets.

## Consequences

- Access/refresh tokens are not stored in JavaScript-readable browser storage.
- CSRF protection is required for cookie-authenticated state changes.
- Object-level authorization is tested explicitly.
- Role claims do not bypass domain rules.
- Email address is not the ownership key.

## Implementation notes

Added in v0.9 (2026-12). These record how the decision is implemented; the decision itself is unchanged.

- The API validates operator access tokens from the configured OIDC provider (`OperationsAuth`) under their own authentication scheme. Demo sessions and operator tokens are never accepted in place of each other.
- `OperationsReader` can read. `OperationsAgent` can read and run fulfilment and return actions. `DemoController` and `PlatformAdmin` grant nothing until something needs them.
- Without a configured provider the operations endpoints do not exist, except in Development, where requests run as a local agent.
- Operations Web signs operators in with Authorization Code and PKCE. Its session is an encrypted, HttpOnly, `SameSite=Lax` cookie holding the access token, so there is no session store to run. Signing out clears the browser's cookie; a copied cookie would stay valid until the token inside it expires.
- There is no refresh token. The session ends with the access token, so a removed role stops working within one token lifetime and operators sign in again when it runs out.
- State changes are server actions, which Next.js only accepts from the site's own origin; `SameSite=Lax` keeps the cookie off cross-site posts as well.
- The API decides what a role can do. The site only shows the reasons it returns.

## Rejected alternatives

- Custom username/password storage.
- One shared customer/operations client and policy boundary.
- Frontend-only authorization.
- Sequential public IDs combined with obscurity.
