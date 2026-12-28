# Changelog

All notable Switchyard changes will be recorded here.

## [Unreleased]

### Added

- Fulfilment foundation that consumes confirmed orders idempotently into Fulfilment-owned work.
- First Ordering domain slice with the Order aggregate and order lines.
- Application use case for creating pending orders through explicit ports.
- Ordering-owned PostgreSQL persistence through EF Core and Npgsql.
- Initial Ordering schema migration and order-number sequence.
- Domain, application, architecture and real PostgreSQL persistence tests.
- Ordering HTTP endpoints for creating and reading orders.
- Durable idempotent order acceptance with retry and concurrent-duplicate coverage.
- Inventory stock and reservation domain model.
- Durable reservation idempotency and last-stock concurrency protection.
- Idempotent reservation release and batched expiry execution.
- Release/expiry race protection that returns reserved stock once.
- Payment authorisation with durable internal and provider idempotency.
- Deterministic payment-provider simulation for authorised, declined and indeterminate outcomes.
- Payments-owned PostgreSQL persistence with concurrent duplicate-authorisation coverage.
- Provider-truth reconciliation for indeterminate payment authorisations.
- Durable reconciliation attempt tracking with authorised, declined and still-unknown outcomes.
- Durable capture and void workflows after successful payment authorisation.
- Provider-idempotent settlement attempts with capture/void mutual exclusion and indeterminate outcomes.
- Provider-truth reconciliation for indeterminate payment capture and void outcomes.
- Durable settlement reconciliation tracking with Succeeded, NotApplied and still-unknown results.
- Ordering transactional outbox for versioned OrderAccepted messages.
- Lease-based outbox claiming with at-least-once dispatch and retry scheduling.
- Transactional Ordering inbox with duplicate-safe local processing and atomic outbox handoff.
- Dedicated Worker host and Azure Service Bus sender for continuous outbox dispatch.
- Inbound Service Bus receiver with manual settlement, bounded retry and durable Ordering inbox routing.
- Real Service Bus emulator integration coverage for publish/complete, abandon/redelivery and dead-letter settlement.
- Durable Ordering order-placement process foundation with per-line inventory reservation commands.
- Durable Inventory reserve-command consumption with inbox/outbox-backed reserved and rejected events.
- Ordering Inventory-outcome progression with stable payment request identity, payment gating and explicit release compensation commands.
- Durable Inventory release-command consumption with inbox/outbox-backed released and expired outcomes.
- Ordering compensation completion after verified Inventory release or expiry outcomes.
- Ordering reservation-validity gating before payment authorisation, with persisted expiry deadlines, legacy-safe schema evolution and earliest-deadline propagation on payment commands.
- Development-only Operations order view: recent-order list with status filter and order-number lookup, order detail with placement stage and per-line reservation outcomes, backed by Ordering-owned queries.
- Ordering-side projection of payment authorisation outcomes (authorised, failed, indeterminate, needs attention), recorded with the placement transition and shown on the Operations order detail.
- Fulfilment state on the Operations order detail: preparation, payment capture, shipments and cancellations, read from Fulfilment's own tables.
- Returns and refunds on the Operations order detail: per-line returned quantities, return requests, receipts and refund status, read from Returns' own tables.
- Catalogue context with products, variants and sellable prices, a public product listing endpoint, a repeatable synthetic demo seed and a customer-web shop page.
- Catalogue-priced, idempotent checkout endpoint and a customer-web basket, checkout and order confirmation.
- Demo stock for every catalogue SKU, loaded with the catalogue by a single repeatable seed script.
- Demo sessions (ADR-0005): hashed 24-hour tokens in a new Access context, checkout requiring a session, orders recording their owner, owner-scoped idempotency and rate limits on session creation and checkout.
- Customer order list and detail scoped to the demo session's own orders, with plain-language status and failure reasons, and My orders pages in customer-web.
- Operations fulfilment actions: prepare, pack, dispatch (requesting payment capture) and deliver as idempotent intent commands, with disabled-action reasons in the Operations order view.
- Operations return actions: authorise a return per order line and receive it, which requests the refund, as idempotent intent commands with disabled-action reasons.
- Customer return requests: owner-only, idempotent and rate-limited, with return and refund status on the customer order page and a Return items page in customer-web. `ConnectionStrings:Returns` is now required at start-up.
- Dispatched stock leaves Inventory: shipment-dispatched lines carry the SKU, and Inventory takes the shipped quantity off on-hand and reserved stock once per shipment and SKU, returning only unshipped stock on release.
- Whole-order cancellation workflow: Fulfilment cancels an order before anything is prepared and publishes `fulfilment.event.order-cancelled.v1`; Ordering then marks the order Cancelled, releases its reservations with reason Cancellation and sends `payments.command.void.v1`, which Payments executes and reconciles like a capture.
- Customer order cancellation: owner-only, idempotent and rate-limited, with a Cancelled status and a Cancel order button on the customer order page while nothing has been prepared.
- Operations order list filters by placement stage and shows undelivered Ordering messages per order; the order detail lists Ordering's outbox messages with delivery state, attempts, next attempt and last error.
- Expired demo sessions are deleted in batches by the Worker, which now requires `SWITCHYARD_ACCESS_CONNECTION_STRING`.
- Operations endpoints require an operator access token with the OperationsReader or OperationsAgent role, and are available outside Development once `OperationsAuth:Authority` and `OperationsAuth:Audience` are set.
- Operator sign-in on operations-web through an OIDC provider, with an encrypted session cookie and the access token sent to the API from the server. A production build needs the `SWITCHYARD_OPERATIONS_*` settings to start.
- OpenTelemetry traces, metrics and logs from the API and Worker, exported when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Every outbox stores trace context, so one trace follows an order across contexts; this adds a `trace_parent` column in Ordering, Inventory, Payments, Fulfilment and Returns.

### Fixed

- `GET /api/orders/{orderId}`, which had no ownership check, is now Development-only; checkout points customers at their own order view.
- Confirmed orders now commit their inventory reservations, so reservation expiry can no longer return stock that belongs to a confirmed order.
- Client-priced order creation (`POST /api/orders`) is now only mapped in Development; customers order through the catalogue-priced checkout.
- A duplicate payment authorisation request that committed between the store's decision and order checks was rejected as a conflict instead of being replayed.
- A fulfilment request whose remaining units were cancelled after the rest were prepared now shows Prepared instead of Partially prepared; a migration corrects requests already saved that way.

## [0.8.0] - 2026-12-18

### Added

- Customer shop: catalogue browsing, basket and catalogue-priced checkout, backed by demo catalogue and stock seeds.
- Demo sessions that own orders, with customer order pages, return requests and cancellation before preparation.
- Operations order view with placement, payment, fulfilment, return and refund state, plus Ordering outbox delivery visibility.
- Operations fulfilment and return actions as idempotent intent commands with disabled-action reasons.
- Whole-order cancellation workflow across Fulfilment, Ordering, Inventory and Payments.
- Dispatched stock leaving Inventory, and Worker cleanup of expired demo sessions.

## [0.7.0] - 2026-11-19

### Added

- Quantity-safe return eligibility, authorisation and receipt handling.
- Returns-owned commercial pricing snapshots for partial refund valuation.
- Durable refund initiation through the Returns outbox.
- Provider-safe refund execution and reconciliation in Payments.
- Returns-side projection of refunded, indeterminate and not-applied outcomes.

## [0.1.0] - 2026-09-16

### Added

- API, Customer Web and Operations Web foundation.
- PostgreSQL 18 local development with Docker Compose.
- Real PostgreSQL integration testing with Testcontainers.
- xUnit v3 tests on Microsoft Testing Platform.
- Architecture decision records and supporting architecture notes.
- GitHub Actions CI, CodeQL and Dependabot.
- Repository verification covering the local quality gates.

### Fixed

- Corrected .NET 10 test discovery so the test projects execute in CI.
- Corrected the PostgreSQL 18 data-volume mount used by local Compose.

### Scope

v0.1.0 contains the engineering foundation only. Order-management behaviour starts in v0.2.0.
