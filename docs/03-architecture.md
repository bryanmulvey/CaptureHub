# 03 | Technical architecture

## System context

```mermaid
flowchart TD
  Browser[Desktop browser / Android PWA] -->|HTTPS same origin cookie| Proxy[Caddy]
  Script[Scripts / Tasker] -->|HTTPS scoped PAT| Proxy
  Client[External MCP client] -->|OAuth access token| Proxy
  Proxy --> Host[ASP.NET Core host: UI assets, REST, OAuth, MCP]
  Host --> App[Application use cases]
  App --> DB[(PostgreSQL)]
  App --> Files[(Private attachment volume)]
  Worker[Hangfire worker in host] --> App
  Worker --> Push[Browser push services]
  Worker --> Webhooks[Approved webhook destinations]
  Host --> UI[React PWA assets]
```

## Technology baseline

.NET 10 LTS and ASP.NET Core minimal API endpoint groups, EF Core 10 + matching Npgsql, PostgreSQL 17, ASP.NET Core Identity + OpenIddict, official MCP C# ASP.NET Core SDK, React/TypeScript strict + Vite, React Router, TanStack Query for server state, Dexie or direct IndexedDB for local queue (choose Dexie), native service worker with versioned precache, Hangfire + Hangfire.PostgreSql, NodaTime for zones and calendar recurrence, Caddy for TLS, Docker Compose, xUnit/Testcontainers, Vitest/Testing Library, Playwright, GitHub Actions. Pin stable versions and container digests; confirm compatibility via build spike. Use PostgreSQL full-text search, no separate search infrastructure. Browser push via VAPID and maintained Web Push library. No Redis, Kubernetes, vector DB, broker or AI. One app instance and worker initially; concurrency safety built into DB, no horizontal scaling promise. Attachments local private storage via IBlobStore; no S3 adapter in v1 (interface permits future adapter).

## Source layout (implementation target)

```
src/CaptureHub.Domain/          entities, value objects, invariants
src/CaptureHub.Application/     use cases, authorization, ports, DTOs
src/CaptureHub.Infrastructure/  EF, filesystem, Identity, scheduling, push
src/CaptureHub.Host/            REST, MCP, OAuth, health, static UI
src/web/                        React, PWA, IndexedDB
 tests/{Unit,Integration,Contract,E2E}/
infra/{compose.yaml,Caddyfile,backup.sh,restore.sh}
```

Domain depends on nothing external; Application depends on Domain; Infrastructure implements ports; Host composes. HTTP and MCP adapters map DTOs to the same use cases. Do not use HTTP loopback between MCP and REST. Application boundaries: Identity, Capture, Notes/Tags, Checklists, Reminders, Search, Views/Preferences, Files, Rules, Integrations, Portability. One EF DB context for domain operations (Identity context may be separate in same DB); use transaction boundaries defined below. No service-per-module deployment.

## Persistence and async consistency

Create/update notes, checklist items, tags, reminder state and rules in short DB transactions. Capture parses command, validates attachments staged to disk, commits note/list/reminder, idempotency record and outbox rows together. Files are staged on same volume, moved atomically to immutable final names before DB commit; if transaction fails remove staged/final orphan, with periodic reconciliation only deleting unreferenced files older than 24h under coordination lock. DB is authoritative. Attachment deletion marks/removes metadata transactionally then enqueues physical deletion, respecting backup maintenance lock. No user-visible note references a missing file on successful normal commit; filesystem crash inconsistency is detected and reported, not silently ignored.

Outbox is polled every 15s by a hosted polling loop with durable DB state; claim using transaction + SKIP LOCKED / lease, retry after 1, 5, 30 minutes then 2, 12 hours, dead-letter after six attempts (initial + five retries). Delivery key stable per occurrence/subscription; external effects at-least-once, receivers deduplicate. Workers must be safe to restart; never rely on only in-memory timers. Reminder due scan every 30s using a dedicated hosted polling loop with DB durability; Hangfire handles periodic cleanup and transfer jobs. DB uniqueness (reminder, scheduled instant) protects occurrence duplication. No network calls inside domain transaction.

## Operational interfaces

Same origin `/` SPA, `/api/v1`, `/mcp`, `/connect/*` OAuth, `/.well-known/*`, `/health/live`, `/health/ready`. No public Hangfire dashboard; optional local CLI diagnostics. Liveness checks process only; readiness checks DB migration compatibility and storage writable; no user content. Request IDs propagated through HTTP, worker and outbox; structured logs and counters for latency, queue age, failures, due reminder lag and storage capacity. No telemetry sent off-box by default. Cache hashed assets only, never cache authenticated API responses. Serve HTML with no-cache; all private responses no-store. HTTP cancellation respected; max body size per limits. Use optimistic concurrency version token. Idempotency keys store request fingerprint and response status/body reference for seven days; capture clientMutationId retained on entry or durable ledger indefinitely to survive long offline replay (including purged note tombstone).

## ADR links

See `decisions/README.md` for rationale and explicit delegated decisions. See data model, rules, security and deployment for normative details.
