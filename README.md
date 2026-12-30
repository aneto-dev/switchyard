# Switchyard

Switchyard is a production-style distributed commerce and fulfilment platform built to explore the engineering problems that appear after a checkout request leaves the happy path.

The project focuses on order management, inventory reservation, payments, fulfilment, cancellation, returns, refunds, asynchronous workflows, idempotency, recovery, security, observability and cloud delivery.

## Current status

**v0.8.0 Customer and Operations product experience - complete**

The v0.2 Ordering core, v0.3 Inventory reservation lifecycle, v0.4 Payments, v0.5 reliable messaging, v0.6 Fulfilment/cancellation, v0.7 Returns/refunds and v0.8 Customer and Operations product experience milestones are complete. v0.9 focuses on security, observability and production hardening.

Implemented so far:

- Order aggregate, order lines and order-time product/price snapshots
- strongly typed order identities and Money
- guarded order-state transitions
- application use case for creating a pending order
- explicit repository, unit-of-work and order-number ports
- Ordering-owned EF Core/Npgsql persistence
- first Ordering PostgreSQL migration and order-number sequence
- real PostgreSQL persistence coverage
- HTTP endpoints for creating and reading orders
- Operations order list/detail over Ordering-owned placement state
- Ordering-side projection of payment authorisation outcomes for the Operations order detail
- Fulfilment, capture, shipment and cancellation state on the Operations order detail
- return requests, receipts and refund status on the Operations order detail
- Catalogue context with a public product listing and a repeatable synthetic demo range
- customer-web shop page listing products, options and prices
- catalogue-priced checkout endpoint and a cookie-held basket in customer-web
- anonymous demo sessions with hashed tokens, owned orders and rate-limited session creation and checkout
- owner-only customer order list and detail with plain-language status, and My orders pages in customer-web
- operations fulfilment actions (prepare, pack, dispatch, deliver) with idempotent action IDs and disabled-action reasons
- operations return actions (authorise per line, receive with refund request) on the same pattern
- role-protected operations endpoints: OperationsReader can view, OperationsAgent can also act
- operator sign-in on operations-web with Authorization Code and PKCE, keeping tokens out of the browser
- OpenTelemetry traces, metrics and logs from the API and Worker, with one trace following an order across messages
- owner-only customer return requests with plain-language return and refund status, and a Return items page in customer-web
- dispatched stock leaving on-hand and reserved inventory, idempotently per shipment and SKU
- whole-order cancellation before preparation: stock released and the payment authorisation voided
- idempotent order acceptance backed by PostgreSQL
- Inventory stock and reservation domain model
- durable reservation request idempotency
- database-enforced last-stock concurrency protection
- configurable reservation expiry timestamp
- idempotent reservation release for compensation and cancellation
- batched expiry execution with row locking and skip-locked processing
- release/expiry race protection so reserved stock is returned once
- Payments domain, application and persistence boundaries
- durable payment authorisation idempotency per logical request/order
- stable provider idempotency keys and retained provider references
- deterministic provider simulation for authorised, declined and indeterminate outcomes
- real PostgreSQL coverage for duplicate and concurrent authorisation safety
- provider-truth reconciliation for indeterminate payment authorisations
- durable reconciliation attempt tracking and safe authorised/declined resolution
- durable capture and void workflows after successful authorisation
- provider-idempotent settlement attempts with capture/void mutual exclusion
- indeterminate settlement outcomes retained for provider reconciliation
- provider-truth reconciliation for uncertain capture and void outcomes
- durable settlement reconciliation tracking with Succeeded, NotApplied and still-unknown outcomes
- concurrency-safe reconciliation that preserves the first definite provider truth
- versioned OrderAccepted integration message written atomically with order acceptance
- durable Ordering outbox with stable message, correlation and causation metadata
- leased PostgreSQL outbox claims using FOR UPDATE SKIP LOCKED
- at-least-once batch dispatcher with durable retry scheduling and lease recovery
- commit/publish crash-window coverage that makes duplicate delivery an explicit design constraint
- durable Ordering inbox keyed by consumer and message ID
- transactional inbox handling that commits local state and outgoing outbox work with the receipt marker
- duplicate and concurrent delivery suppression with conflicting message-ID detection
- handler failure rollback so unsuccessful local work remains retryable
- dedicated Worker host for continuous Ordering outbox dispatch
- Azure.Messaging.ServiceBus sender adapter with stable message, correlation and causation metadata
- Microsoft Entra authentication for cloud Service Bus and connection-string support for the local emulator
- official Azure Service Bus emulator configuration for local development
- durable Inventory inbox/outbox processing for reservation commands
- versioned Inventory reserved/rejected events with correlation and causation metadata
- Ordering consumption of Inventory outcomes with per-line process progression
- payment authorisation commands only after every order line is reserved
- stable payment authorisation request identity persisted with the placement process
- persisted Ordering reservation-expiry deadlines with stale-reservation compensation before payment
- payment authorisation commands carry the earliest reservation-validity deadline for downstream enforcement
- legacy-safe migration of reservation-backed placement rows without fabricated expiry timestamps
- explicit Inventory release commands for rejection compensation, including late reservations
- durable Inventory release-command consumption with atomic inbox, reservation lifecycle and outbox handling
- released/expired Inventory outcomes that complete Ordering compensation before the order fails
- Fulfilment consumes confirmed-order events through its own durable inbox
- confirmed order lines are copied into an idempotent Fulfilment request without reaching back into Ordering
- Fulfilment units can prepare partial quantities across multiple units while preserving the remaining cancellable quantity
- Fulfilment owns the prepare-vs-cancel race under a row lock and durably records accepted or rejected cancellation decisions
- prepared fulfilment units can be grouped into shipments
- shipment creation, dispatch and delivery publish durable quantity-aware Fulfilment events
- Returns consumes delivered-shipment facts through its own durable inbox
- delivered quantities are projected per order line without reaching into Fulfilment persistence
- duplicate shipment-delivery messages are replay-safe and cannot inflate return eligibility
- return requests are authorised against remaining delivered quantity under the Returns transaction boundary
- authorised return quantity reduces remaining eligibility without pretending the item has already been received
- concurrent return requests cannot reserve the same delivered quantity twice
- authorised return requests can be partially or fully received without changing total return eligibility
- return receipt replay is idempotent and receipt quantities cannot exceed outstanding authorisation
- Ordering publishes a separate price-complete commercial snapshot without changing the existing OrderConfirmedV1 contract
- Returns owns the PaymentId, currency and line unit-price snapshot required to value later partial refunds
- accepted return receipts atomically stage quantity-valued payment refund commands through a Returns transactional outbox
- Payments durably accepts refund requests only for definitely captured payments and prevents cumulative over-refunding
- refund execution uses a durable provider-invocation claim before external I/O
- definite provider refunds resolve to Succeeded and publish `payments.event.refunded.v1`
- unknown provider outcomes resolve to Indeterminate and are reconciled without a second blind refund call
- reconciliation can resolve an indeterminate refund to Succeeded or NotApplied and publishes the corresponding final outcome
- Returns keeps a local per-receipt refund projection for customer and operations views
- refund outcome events advance that projection without cross-reading Payments persistence, while stale indeterminate delivery cannot downgrade a terminal outcome
- first shipment dispatch atomically stages the one full-payment capture command through Fulfilment's transactional outbox
- Payments consumes capture commands through its existing provider-idempotent settlement workflow
- Payments publishes captured, indeterminate and not-applied capture outcomes through its durable outbox
- Fulfilment records payment-capture state separately from physical shipment state and applies outcomes idempotently
- indeterminate captures are reconciled against provider truth by a dedicated background cycle
- resolved capture reconciliation publishes the final captured or not-applied outcome exactly once
- domain, application, API and architecture tests

The Worker includes inbound Service Bus receive and settlement infrastructure, and Ordering now has the durable order-placement process-manager foundation. v0.5 is extending that workflow across Inventory and Payments through explicit commands and events.

## Architecture direction

Switchyard starts as a modular monorepo. Business contexts keep explicit ownership but do not become separate microservices just because they are separate bounded contexts.

The target runtime evolves toward:

```text
Customer Web/BFF ----+
                      +----> internal Switchyard API ----> PostgreSQL
Operations Web/BFF --+                 |
                                        +----> durable outbox
                                                  |
                                             Switchyard Worker
                                                  |
                                           Azure Service Bus
```

The initial bounded contexts are:

- Catalogue
- Ordering
- Inventory
- Payments
- Fulfilment
- Returns
- Notifications
- Identity/Access

See the [Architecture overview](docs/architecture/overview.md), [Context map](docs/architecture/context-map.md) and [ADRs](docs/adr/README.md).

## Stack

- .NET 10 LTS and ASP.NET Core
- Next.js 16 with TypeScript and Tailwind CSS
- PostgreSQL 18
- EF Core and Npgsql
- xUnit v3 on Microsoft Testing Platform
- Testcontainers
- Docker Compose
- GitHub Actions and CodeQL

Azure Container Apps and Terraform are introduced when the corresponding behaviour needs them.

## Prerequisites

- .NET SDK 10.0.401 or a compatible supported 10.0.4xx patch
- Node.js 24 LTS
- npm
- Docker Desktop or another Docker-compatible engine
- Git

## Quick start

From a clean clone at the repository root:

```powershell
Copy-Item .env.example .env
npm ci
docker compose -f infrastructure/local/compose.yml up -d postgres
./scripts/apply-access-migrations.ps1
./scripts/apply-catalogue-migrations.ps1
./scripts/apply-ordering-migrations.ps1
./scripts/apply-inventory-migrations.ps1
./scripts/apply-payments-migrations.ps1
./scripts/apply-fulfilment-migrations.ps1
./scripts/apply-returns-migrations.ps1
./scripts/seed-demo.ps1
dotnet restore Switchyard.sln
dotnet build Switchyard.sln -c Release --no-restore
dotnet test Switchyard.sln -c Release --no-build
npm run lint
npm run typecheck
npm run build:web
```


## Worker and local Service Bus

`Switchyard.Worker` dispatches durable Ordering, Inventory and Payments outbox messages to the `switchyard-events` Service Bus topic.

For the public Azure environment, configure `SWITCHYARD_SERVICEBUS_NAMESPACE` with the fully qualified namespace and use Microsoft Entra RBAC. Do not configure a cloud connection string.

For local development, Switchyard includes configuration for the official Azure Service Bus emulator. Review the Microsoft Service Bus emulator and SQL Server container license terms before setting `SWITCHYARD_SERVICEBUS_ACCEPT_EULA=Y`. Then set a strong local-only SQL password and start the emulator:

```powershell
docker compose -f infrastructure/local/servicebus-emulator.compose.yml up -d
```

Set the Ordering, Inventory, Payments, Fulfilment, Returns and Access PostgreSQL connection strings and the local emulator connection string in the Worker process environment, then run:

```powershell
dotnet run --project src/Switchyard.Worker
```

The local emulator defines an `ordering` subscription for Inventory outcomes, payment-authorisation outcomes and `fulfilment.event.order-cancelled.v1`, an `inventory` subscription for `inventory.command.reserve.v1`, an active `inventory-release` subscription for `inventory.command.release.v1`, `inventory.command.commit.v1` and `fulfilment.event.shipment-dispatched.v1`, an active `payments` subscription for `payments.command.*`, a `fulfilment` subscription for `ordering.event.confirmed.v1` plus payment-capture outcomes, and a `returns` subscription for `fulfilment.event.shipment-delivered.v1`. Ordering, Inventory and Payments receive in PeekLock mode with automatic completion disabled. A message is completed only after its durable consumer boundary succeeds. Malformed, unsupported, conflicting or explicitly non-retryable messages are dead-lettered. Retryable failures use bounded exponential backoff with jitter before abandonment; each subscription's `MaxDeliveryCount` provides the bounded redelivery limit.

Ordering now persists a durable order-placement process at checkout and emits one `inventory.command.reserve.v1` command per order line in the same transaction as the Pending order and outbox work. The process starts in `AwaitingInventory` with a stable reservation request identity per line.

Inventory consumes `inventory.command.reserve.v1` through its own Service Bus subscription. Reservation state, the durable Inventory inbox receipt and the resulting `inventory.event.reserved.v1` or `inventory.event.rejected.v1` outbox event commit within the Inventory consistency boundary.

Ordering now consumes those Inventory outcomes through its durable inbox. Per-order process updates are serialized with a PostgreSQL row lock so concurrent line outcomes cannot lose state. When every line is reserved and every persisted reservation is still valid, Ordering persists the stable payment authorisation request identity, moves the process to `AwaitingPayment` and atomically writes `payments.command.authorise.v1` with the earliest reservation expiry as its validity deadline. If an arriving reservation is already expired, or an earlier reservation expires while Ordering is waiting for the remaining line outcomes, Ordering enters compensation instead of requesting payment. A rejection also moves the process into compensation, marks already reserved lines `AwaitingRelease` and writes `inventory.command.release.v1`; a reservation that arrives after compensation has started is immediately scheduled for release. If every line is rejected before any reservation needs compensation, the order and process fail without requesting payment.

When Ordering confirms an order it writes one `inventory.command.commit.v1` per reserved line in the same transaction. Inventory marks those reservations committed, so they stop being temporary holds: the expiry sweep skips committed reservations, while release stays possible for cancellations after confirmation. Ordering only confirms against live reservations, so a commit for a reservation that is missing, released or already expired means the contexts disagree and is dead-lettered for an operator. The expiry sweep is not scheduled yet; when it is, it needs a grace period beyond Ordering's confirmation deadline so a commit in flight cannot lose that race.

Stock leaves Inventory when Fulfilment dispatches it. Inventory consumes `fulfilment.event.shipment-dispatched.v1`, whose lines now carry each SKU alongside the order line, and takes the shipped quantity off both on-hand and reserved stock. It records each SKU of each shipment in `inventory.stock_dispatches` and how much of each reservation has shipped, oldest reservation first. A shipment reported twice changes stock once, and a dispatch that overtakes its commit message commits the reservation itself. Releasing a reservation after part of it has shipped returns only what is still held. A shipment that takes more than Inventory holds for the order, repeats with different lines, or predates SKUs on shipment lines is dead-lettered for an operator to reconcile.

A whole order can be cancelled until any of it is prepared. Fulfilment takes that decision under the same row lock that preparation uses, so a cancel and a prepare cannot both win, and it records the cancellation and publishes `fulfilment.event.order-cancelled.v1` in one transaction. Once a unit is prepared the cancellation is recorded as rejected and nothing is published. Ordering consumes the event, marks the order and its placement process Cancelled, and writes one `inventory.command.release.v1` per reservation with reason `Cancellation` plus one `payments.command.void.v1` in the same transaction. The void reuses the cancellation ID as its request ID, so a redelivered event cannot void twice. Payments runs the void through the same settlement workflow as capture: one settlement per payment, so a capture that arrives after a void is refused, and an uncertain void is reconciled against the provider and published as `payments.event.voided.v1` or `payments.event.void-not-applied.v1`. Nothing has been captured at this point, because capture only happens at the first dispatch. Customers start it from their order page (see Customer orders).

Inventory consumes `inventory.command.release.v1` through the dedicated `inventory-release` subscription. Reservation release state, the durable Inventory inbox receipt and the resulting `inventory.event.released.v1` or `inventory.event.expired.v1` outbox event commit within one Inventory transaction. The release command carries the original reservation request ID so Inventory can verify that the request, order and reservation belong together before returning stock. Released and expired events report the persisted release or expiry time rather than the later observation time. Ordering consumes those outcomes through its durable inbox and marks compensation complete only for the matching reservation request; once every compensation obligation is satisfied, the placement process and Pending order move to `Failed`. Payments now consumes `payments.command.authorise.v1` through a durable inbox claim. Reservation validity is checked before a first provider side effect, and a durable provider-invocation marker is claimed before the provider call so recovery never blindly creates a second authorisation. The resulting authorised, declined or indeterminate outcome is written to the Payments outbox and dispatched back to Ordering.

Indeterminate authorisations are reconciled against provider truth by a bounded background cycle using the same provider identity. Definite reconciliation outcomes are persisted atomically with their outgoing Payments event. Repeated unknown results stop after the configured attempt policy and emit `payments.event.authorisation-needs-attention.v1`; Ordering then moves the placement process to `NeedsAttention`. Ordering also refuses to confirm against an expired reservation and handles reservation expiry while payment is awaiting or indeterminate.

When the first shipment is dispatched, Fulfilment persists a stable full-payment capture request and writes `payments.command.capture.v1` in the same transaction. Payments executes that request with provider idempotency, publishes a captured or indeterminate outcome, and Fulfilment records the payment result without rewriting the shipment's physical dispatch history. Indeterminate captures are retried by the settlement-reconciliation worker; a definite provider result is persisted atomically with the final `payments.event.captured.v1` or `payments.event.capture-not-applied.v1` outbox event.

The emulator is development/test infrastructure only. Inbox idempotency remains authoritative even when broker duplicate-detection features are available.

Real broker integration verification is opt-in because starting the Microsoft Service Bus emulator and SQL Server containers requires explicit licence acceptance:

```powershell
.\scripts\verify-servicebus-emulator.ps1 -AcceptEula -Runs 3
```

The verifier uses disposable containers, keeps `.env.example` at `SWITCHYARD_SERVICEBUS_ACCEPT_EULA=N`, uses alternate host ports by default and removes the emulator environment after the run. It verifies real publish/receive/complete, abandon/redelivery, dead-letter settlement, reserve-command routing, release-command routing, Payments command routing and a real Payments command-to-outcome flow through the Azure Service Bus SDK.
## Catalogue

Catalogue owns product identity and the current sellable price for each variant. Variant SKUs are unique across the catalogue because Ordering and Inventory already use them as product identity.

```text
GET /api/catalogue/products
```

The endpoint is public in every environment, since browsing needs no identity. It returns published products that have at least one active variant, ordered by name, with their active variants in display order. `apps/customer-web` renders them on its home page using `SWITCHYARD_API_URL`.

The demo range is synthetic and lives in `infrastructure/local/seed/`: `catalogue-demo.sql` for products and prices and `inventory-demo.sql` for stock of every demo SKU, both loaded by `./scripts/seed-demo.ps1`. Seeds are kept out of the migrations so demo data never becomes schema history, and they can be re-run safely. The stock seed only inserts missing SKUs, so re-running it during a demo cannot reset stock underneath live reservations. `BIKE-001-58` is deliberately short (2 on hand) so the demo can show a stock rejection and its compensation. Catalogue has no domain project yet: this slice is read-only, so the invariants (unique slugs and SKUs, positive prices, ISO currency codes) are database constraints until product management or pricing changes need domain behaviour.

## Demo sessions

Public visitors get a short-lived, capability-limited demo session (ADR-0005) instead of an account.

```text
POST /api/demo-sessions        ->  { "token": "...", "expiresAtUtc": "..." }
Authorization: DemoSession <token>
```

The token is random, valid for 24 hours and stored only as a SHA-256 hash in the Access context's `access.demo_sessions` table. Orders placed with a session record `demo:<session id>` as their owner, and idempotency keys are scoped to that owner. Session creation is rate limited per client address and checkout per session; both limits are configurable under `RateLimits`. `apps/customer-web` starts a session at first checkout and keeps the token in an httpOnly cookie, so browser JavaScript never sees it. The Worker deletes expired sessions in batches (`SWITCHYARD_DEMO_SESSION_CLEANUP_BATCH_SIZE`, default 500, every `SWITCHYARD_DEMO_SESSION_CLEANUP_POLL_MINUTES`, default 15), so it now needs `SWITCHYARD_ACCESS_CONNECTION_STRING`. Orders a session placed keep its owner reference; cleaning up that demo data is not done yet. See the implementation notes in ADR-0005.

## Customer orders

```text
GET /api/customer/orders
GET /api/customer/orders/{orderId}
Authorization: DemoSession <token>
```

Customers see only orders their session owns. Ownership is part of the Ordering query itself, so another session's order is indistinguishable from one that does not exist and returns `404` (ADR-0004). The status is deliberately coarse: Processing, Taking a little longer (payment still being confirmed or an operator involved), Confirmed, Shipped, Delivered, Cancelled, or Not completed with a reason (out of stock, payment declined, or payment taking too long). Shipment progress comes from Fulfilment, read only after Ordering has confirmed ownership, so `ConnectionStrings:Fulfilment` is now required. Returns works the same way: once something is delivered, the order page shows each return as Return requested, Received, Refunded or Refund taking a little longer, with the refund amount, and `ConnectionStrings:Returns` is required too. Internal identifiers, provider references and workflow states stay in the Operations view. `apps/customer-web` shows these as **My orders** and an order page, linked from the checkout confirmation, and never starts a session just to show the list.

Customers request returns themselves:

```text
POST /api/customer/orders/{orderId}/returns
Authorization: DemoSession <token>
{ "requestId": "<new GUID per form>", "lines": [{ "orderLineId": "<order line>", "quantity": 1 }] }
```

Ownership is checked first, so another session's order is a `404` like any unknown order. Anything delivered and not already returned or on its way back can be returned, and Returns authorises it straight away; asking for more, or before anything is delivered, is a `409`. The request ID becomes the return request ID, so a repeated submit replays instead of asking twice. Requests are rate-limited per session (`RateLimits:ReturnRequestsPerMinute`, default 10). The customer then sends the items back, and an operator records their arrival, which starts the refund. customer-web adds a **Return items** page to delivered orders.

Customers can also cancel a whole order until anything is prepared:

```text
POST /api/customer/orders/{orderId}/cancellation
Authorization: DemoSession <token>
{ "requestId": "<new GUID per form>" }
```

Ownership is checked first, as for returns. The request ID becomes Fulfilment's cancellation ID, so a repeated submit replays. Cancelling an order that is still being placed, has failed, is already cancelled, or has started being prepared is a `409` with a reason; Fulfilment takes the final decision under its row lock, so a customer and an operator acting at the same moment cannot both win. The order shows as Cancelled as soon as Fulfilment accepts, before Ordering has released the stock and voided the payment. The order detail returns `canCancel`, and customer-web shows a **Cancel order** button while it is true. Requests are rate-limited per session (`RateLimits:CancellationsPerMinute`, default 10).

The order page also shows how the system handled the order, step by step:

```text
GET /api/customer/orders/{orderId}/timeline
Authorization: DemoSession <token>
```

Each step has a name, a status (`Done`, `InProgress` while a service is working, `Waiting` for a person, or `Problem`) and the time it happened, or `null` when it has not happened yet or no context recorded a time. The steps come from what Ordering, Fulfilment and Returns already store, after the same ownership check, and leave out message contents, identifiers, provider references and errors (ADR-0005). customer-web explains them under **Behind the scenes** and refreshes the page while a service is working, for up to two minutes without a change.

In the public demo, a visitor can also play the warehouse for their own order:

```text
POST /api/customer/orders/{orderId}/demo-steps
Authorization: DemoSession <token>
{ "requestId": "<new GUID per form>", "step": "Pack" }
```

The steps are `Pack`, `Dispatch`, `Deliver` and `ReceiveReturn`. The timeline's `nextDemoStep` names the only one that is possible now, and any other step is a `409`, so a stale page or a repeated click cannot skip ahead or act twice. Each step runs the same action an operator would, and `Pack` prepares and packs everything on the order. The endpoint exists only when `DemoOrderSteps:Enabled` is `true`, which is the default in Development only. Requests are rate-limited per session (`RateLimits:DemoOrderStepsPerMinute`, default 20).

## Basket and checkout

```text
POST /api/checkout
Idempotency-Key: <one key per basket version>

{ "lines": [ { "skuCode": "PUMP-001", "quantity": 2 } ] }
```

Checkout requires a demo session, and the order records the session as its owner. Customers send only SKUs and quantities. The API reads each SKU's current name and price through Catalogue's read query and passes those lines to Ordering's existing order handler, so Ordering never reads Catalogue's tables and the client never sets a price. Repeated SKUs are merged, each SKU is capped at 10 for the public demo, and SKUs that are unknown, inactive or on an unpublished product are rejected per line. The response matches `POST /api/orders`: `201` for a new order, `200` for a replay of the same key and basket, and `409` if the key is reused with different content, which includes a retry after a catalogue price change and the same key from another session. A missing, tampered or expired session gets `401`.

`apps/customer-web` keeps the basket in an httpOnly cookie holding only SKUs, quantities and a checkout key. The key changes whenever the basket changes, so a repeated "Place order" replays the same order while a changed basket is a new checkout. Prices on the basket page are read fresh from the catalogue for review; the order total always comes from the API. The confirmation page shows the order number and total from the checkout response rather than reading the order back, because customer order pages wait for customer identity (ADR-0004).

`POST /api/orders` accepts client-supplied names and prices, so the API only maps it in the `Development` environment, for local work and the ordering tests. Everywhere else, orders are created through `/api/checkout`. `GET /api/orders/{orderId}` reads any order without an ownership check, so it is Development-only as well; checkout's `Location` header points to the customer order instead.

## Security headers

Both sites send a Content-Security-Policy with a new nonce for every response (`proxy.ts`), so only the site's own scripts and styles run, and injected markup does not. The policy also stops other sites from framing the pages and limits where forms can go; operations-web allows the configured identity provider as well, because signing out ends there. The remaining headers are fixed and set in `next.config.ts`: `Strict-Transport-Security` (production builds), `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy` and `Cross-Origin-Opener-Policy`.

Nonces need every page to be rendered per request, which both sites already do. Avoid inline `style` attributes, because the policy blocks them.

## Ordering API

Create an order (Development only, like reading one by ID; customers use `/api/checkout` and `/api/customer/orders`):

```http
POST /api/orders
Content-Type: application/json
Idempotency-Key: checkout-20260918-001

{
  "lines": [
    {
      "skuCode": "BIKE-001",
      "productName": "Road Bike",
      "quantity": 1,
      "unitPriceAmount": 1299.99,
      "currency": "GBP"
    }
  ]
}
```

The first successful request returns `201 Created` with a `Location` header for `GET /api/orders/{orderId}`. Repeating the same request with the same `Idempotency-Key` returns `200 OK` with the same order. Reusing that key with a different request returns `409 Conflict`.

Database migrations remain explicit deployment work. The API does not migrate the database on startup.

`/health/live` stays process-only while `/health/ready` checks the Ordering, Catalogue and Access PostgreSQL dependencies.

## Traces, metrics and logs

The API and Worker export OpenTelemetry traces, metrics and logs over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, and nothing otherwise. To look at them locally, start the viewer, set the variable for both processes and open `http://localhost:18888`:

```text
docker compose -f infrastructure/local/telemetry.compose.yml up -d
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317
```

A checkout is one trace across both processes. Each outbox row stores the W3C `traceparent` of the work that wrote it, the relay publishes it as a Service Bus property, and the consumer continues it, so later messages join the same trace. A missing or malformed value starts a new trace and never affects the message. Reconciliation loops and operator actions start their own traces; the correlation ID, on every message span, ties them to the order. Worker database polling is left out because it would bury everything else.

Switchyard's own metrics are `switchyard.outbox.attempts` (published or failed), `switchyard.outbox.delay` (written to published) and `switchyard.message.consume.duration` (completed, retried or dead-lettered). Their labels are message type, subscription and outcome only, never IDs (ADR-0006).

## Operations order view

The first v0.8 slice gives operators a read-only view of orders and where each one is in the placement workflow. It reads Ordering-owned data only.

```text
GET /api/operations/orders?status=Pending&placementState=NeedsAttention&orderNumber=SW-00100000&limit=25
GET /api/operations/orders/{orderId}
GET /api/operations/orders/{orderId}/fulfilment
GET /api/operations/orders/{orderId}/returns
```

`status`, `placementState`, `orderNumber` and `limit` (1-100, default 25) are optional, and the filters combine. The list is newest first and includes the placement stage and how many of the order's Ordering outbox messages are not yet published; the detail adds each line's reservation state, reservation ID and expiry.

The detail also lists every message Ordering wrote to its outbox for the order (correlated by order ID, indexed by `ix_ordering_outbox_correlation`) with its delivery state: Published, Pending (not tried yet) or Retrying (failed at least once), plus the attempt count, the next attempt time and the last error. An order stuck in placement usually shows why here: a command that never left Ordering, or one the relay keeps failing to publish. Messages written by other contexts are not shown yet.

The detail also shows the latest payment authorisation outcome Payments reported. Ordering already consumes those outcomes to drive placement, so it records the payment ID, provider reference, reason and reconciliation attempts in `ordering.order_payment_authorisations` within the same inbox transaction. Outcomes only move forward (indeterminate, then needs attention, then authorised or failed), so stale or replayed messages cannot overwrite a later outcome, and a conflicting payment identity or terminal outcome is dead-lettered. The fulfilment endpoint reads Fulfilment's own tables: preparation status, payment capture (Fulfilment already projects capture outcomes), shipments and cancellations. It returns 404 until Fulfilment has accepted the confirmed order. Each context answers from its own schema and the order page calls both endpoints in parallel. Copying this data into a separate operations projection would add a pipeline without new information while the contexts share one deployment.

Operators move an order through fulfilment with explicit intent commands rather than status edits (ADR-0004):

```text
POST /api/operations/orders/{orderId}/fulfilment/prepare
POST /api/operations/orders/{orderId}/fulfilment/shipments
POST /api/operations/orders/{orderId}/fulfilment/shipments/{shipmentId}/dispatch
POST /api/operations/orders/{orderId}/fulfilment/shipments/{shipmentId}/deliver
{ "actionId": "<new GUID per click>" }
```

They call the existing Fulfilment handlers: prepare everything still outstanding, pack prepared units into a shipment, dispatch it (the first dispatch requests payment capture in the same transaction) and mark it delivered (which publishes `shipment-delivered` and opens Returns). The action ID becomes the unit or shipment ID, or the events' causation ID, so a repeated click replays instead of acting twice. The fulfilment view returns every action with whether it is allowed now and, if not, why ("Nothing left to prepare.", "Not dispatched yet."), and operations-web shows disabled buttons with those reasons. An action the state has moved past returns `409`.

The returns endpoint follows the same pattern over Returns' own tables: delivered, awaiting-return and returned quantities per line, return requests with their receipts, and the refund status Returns has projected for each receipt. It returns 404 until a shipment for the order has been delivered.

Operators handle returns the same way:

```text
POST /api/operations/orders/{orderId}/returns/requests
{ "actionId": "<new GUID>", "orderLineId": "<order line>", "quantity": 1 }
POST /api/operations/orders/{orderId}/returns/requests/{returnRequestId}/receipts
{ "actionId": "<new GUID>" }
```

Authorising takes a quantity for one line, up to what was delivered and is not already returned or awaiting return. Receiving records everything still outstanding on the request; the existing Returns handler values it from Returns' commercial snapshot of the order and requests the refund in the same transaction. The action ID becomes the return request or receipt ID, so a repeated click replays. A receipt is refused with `409` until the commercial snapshot has arrived, so nothing is received without a refund amount.

Every operations endpoint requires an operator access token (`Authorization: Bearer <token>`) with a role from ADR-0004 in its `roles` claim. `OperationsReader` can use the `GET` endpoints; `OperationsAgent` can also run the actions. A missing or invalid token gets `401`, a token without the right role gets `403`, and demo sessions are never accepted. The API validates tokens against the OIDC provider in these settings, which must be set together:

```text
OperationsAuth:Authority   https URL of the provider's issuer
OperationsAuth:Audience    audience the provider puts in tokens for this API
```

Without them the operations endpoints are not mapped at all, except in `Development`, where every operations request runs as a local agent so `apps/operations-web` works without a provider.

Operators sign in to `apps/operations-web` through the same provider, and it sends their access token to the API from the server. Someone who can only view sees the actions disabled with the reason. [Operator sign-in](docs/security/operator-sign-in.md) lists the settings and what to register. With none of them set, `npm run dev:operations` runs without sign-in against a Development API; a production build refuses to start.

`apps/operations-web` renders the list at `/orders` and the detail at `/orders/{orderId}`. It calls the API server-side using `SWITCHYARD_API_URL` (default `http://localhost:5000`). The API needs `ConnectionStrings:Ordering`, `ConnectionStrings:Access`, `ConnectionStrings:Fulfilment` and `ConnectionStrings:Returns`, all required at start-up.
## Verification

Run the repository check with an ephemeral local PostgreSQL dependency:

```powershell
./scripts/verify-repository.ps1 -CleanupDockerCompose
```

## Repository layout

```text
apps/
  customer-web/
  operations-web/
src/
  Switchyard.Api/
  Switchyard.IntegrationContracts/
  Switchyard.Messaging/
  Switchyard.Messaging.ServiceBus/
  Switchyard.Observability/
  Switchyard.Worker/
  Switchyard.Access.Application/
  Switchyard.Access.Infrastructure/
  Switchyard.Catalogue.Application/
  Switchyard.Catalogue.Infrastructure/
  Switchyard.Inventory.Domain/
  Switchyard.Inventory.Application/
  Switchyard.Inventory.Infrastructure/
  Switchyard.Fulfilment.Domain/
  Switchyard.Fulfilment.Application/
  Switchyard.Fulfilment.Infrastructure/
  Switchyard.Payments.Domain/
  Switchyard.Payments.Application/
  Switchyard.Payments.Infrastructure/
  Switchyard.Returns.Domain/
  Switchyard.Returns.Application/
  Switchyard.Returns.Infrastructure/
  Switchyard.Ordering.Domain/
  Switchyard.Ordering.Application/
  Switchyard.Ordering.Infrastructure/
tests/
  Switchyard.Api.Tests/
  Switchyard.Messaging.Tests/
  Switchyard.IntegrationTests/
  Switchyard.Ordering.Domain.Tests/
  Switchyard.Ordering.Application.Tests/
  Switchyard.Payments.Domain.Tests/
  Switchyard.Payments.Application.Tests/
  Switchyard.Returns.Domain.Tests/
  Switchyard.Architecture.Tests/
infrastructure/
  local/
    seed/
docs/
  architecture/
  adr/
  security/
  testing/
scripts/
```

More projects are added only when they contain real implementation.

## Roadmap

- v0.1 - Engineering foundation - complete
- v0.2 - Order Management Core - complete
- v0.3 - Inventory Reservation - complete
- v0.4 - Payments and provider simulation - complete
- v0.5 - Messaging, outbox/inbox and durable placement workflow - complete
- v0.6 - Fulfilment and cancellation - complete
- v0.7 - Returns and refunds - complete
- v0.8 - Customer and Operations product experience - complete
- v0.9 - Security, observability and production hardening - in progress
- v1.0 - Public portfolio release

## License

MIT. See [LICENSE](LICENSE).
