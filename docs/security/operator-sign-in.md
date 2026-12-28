# Operator sign-in

Operations Web signs operators in through an OpenID Connect provider and calls the API with their access token (ADR-0004). It has been tested with a stand-in provider, not yet with a real Microsoft Entra External ID tenant.

## What the provider needs

1. An application for the **API**, exposing one delegated permission (scope), with the app roles `OperationsReader` and `OperationsAgent`. Assign operators to a role. The role must appear in the `roles` claim of the access token issued for the API.
2. A web application for **Operations Web** with a client secret, permission to request that scope, and two redirect URIs:
   - `<site>/auth/callback`, where sign-in returns;
   - `<site>/sign-in`, where sign-out returns.

In Entra, set `requestedAccessTokenVersion` to `2` in the API application's manifest. The token's audience is then the API application's client ID.

## Settings

Operations Web needs all of these, or none for local development:

| Setting | Value |
| --- | --- |
| `SWITCHYARD_OPERATIONS_URL` | Public address of the site, without a path |
| `SWITCHYARD_OPERATIONS_AUTHORITY` | The provider's issuer |
| `SWITCHYARD_OPERATIONS_CLIENT_ID` | Client ID of the Operations Web application |
| `SWITCHYARD_OPERATIONS_CLIENT_SECRET` | Its client secret |
| `SWITCHYARD_OPERATIONS_API_SCOPE` | Full name of the API scope |
| `SWITCHYARD_OPERATIONS_SESSION_KEY` | 32 random bytes in base64, from `openssl rand -base64 32` |

The API needs `OperationsAuth:Authority` (the same issuer) and `OperationsAuth:Audience`.

Copy the issuer exactly from the `issuer` value in the provider's `/.well-known/openid-configuration` document. Sign-in fails if it differs, even by a trailing slash or host name.

Changing the session key signs everyone out. Every instance of the site needs the same key. Keep the key and the client secret out of the repository.

## When something is wrong

- **"Sign-in didn't complete"**: the site's log has the reason.
- **"The Switchyard API did not accept this sign-in"**: the token's issuer or audience does not match the API's `OperationsAuth` settings.
- **"Your account does not have an operations role"**: the account has no role, or the role is not in the access token.
