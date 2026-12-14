# Architectural decisions and assumptions

Status accepted by delegation; change only with a documented reason, affected requirements/contracts/test updates, and migration implications. Owner explicitly specified web core, easy Android capture, no initial embedded AI, REST API/MCP and delegated remaining design. Name is provisional.

| ADR | Decision | Alternatives and reason | Consequence |
|---|---|---|---|
| 001 | Modular monolith .NET 10 + React + PostgreSQL | Microservices, Python, Node, Blazor; .NET familiar and straightforward for shared backend and MCP. | One deployable host, clear internal boundaries. |
| 002 | PWA with Android Chrome share target, local queue | Native Android/SMS; PWA minimizes code and external fees. | OS integration and background sync vary; manual fallback and real device gate. |
| 003 | No embedded AI; deterministic rules and FTS, external MCP | LLM categorization/embeddings; not wanted initially. | Predictable, offline-compatible core; AI clients may optionally process exposed data. |
| 004 | REST OpenAPI and MCP with shared use cases | MCP wrapping REST over loopback; unnecessary transport duplication. | Separate auth adapters, common domain tests. |
| 005 | Identity + scoped PATs + OpenIddict OAuth for MCP | Static shared token or external IdP; OAuth interoperable and no cloud service required. | More auth complexity; pre-registration default, compatibility spike and client test. |
| 006 | Local attachment volume + PostgreSQL FTS | S3/Elasticsearch; avoid services until needed. | Single host backup includes files and keys; no file content search. |
| 007 | Durable DB state/outbox, Hangfire periodic jobs, DB polling | Redis/broker/in-memory timers; keep infrastructure small, durable recurrence. | At-least-once delivery; receiver dedup; no exactly-once promise. |
| 008 | Owner-isolated data, single-owner by default | Shared workspaces/public signup; privacy and simplicity. | Composite FKs and scope checks from start, no collaboration. |
| 009 | Markdown/plain text, no URL scraping | Rich text and preview fetch; simplify capture and reduce SSRF. | Links displayed as links; image/PDF local preview safe only. |
| 010 | Structured schedules plus bounded English parser | NLP/LLM/date parser guessing; deterministic behavior. | Limited syntax, fallback retains content. |
| 011 | TLS LAN/VPN default; Caddy Compose | Cloud public service/Kubernetes; owner control and low cost. | Cloud MCP needs authorized reachability; no assumed public endpoint. |
| 012 | Canonical versioned ZIP portability | Database-only export; user ownership. | Merge import remaps IDs, disables reminders/rules; DB backup distinct from export. |
| 013 | Explicit save, soft trash, no MCP destructive purge | Autosave everywhere/hard delete; avoid lost edits and unsafe agent writes. | Draft conflict UI and 30-day retention. |
| 014 | Minimal webhooks, HTTPS public-only, no inbound SMS/email | Provider dependencies and SSRF risks. | Local integrations use REST polling; no required paid services. |
| 015 | Open-source MIT default for newly authored code, no copied branding | Proprietary or copyleft; personal extensibility. | Implementation owner decides publication; audit dependency licenses; no automatic publication. |

## Assumptions register

- A1: One primary owner with modest scale (25k notes), Linux host with Compose and HTTPS; no hosted service required. Validate actual resources before deployment.
- A2: Android Chrome installed PWA is primary target, native Samsung/browser share availability not guaranteed. Manual capture works in other modern browsers. Physical device test pending.
- A3: External MCP client supports stable Streamable HTTP and OAuth client registration/metadata accepted by server; client-specific compatibility not established. Test one standards-compliant client, document others.
- A4: No AI in app includes no semantic search, OCR or transcription. External AI may send data only through explicitly authorized interfaces; its privacy policy is external.
- A5: One-time and recurring reminders are best-effort notifications; no safety-critical use. Web Push may use vendor services, but in-app works without them.
- A6: No mandatory external costs; domain/host/push network costs depend on deployment. No cost estimate guaranteed.
- A7: UI does not exactly replicate MindChuk; scope based on requested product goals and previous decisions, with additional security/portability defaults. SMS/WhatsApp/email/extension deferred intentionally.
- A8: All schemas are logical specifications; generated code, exact dependency versions, performance, browser behavior and live integration are not tested in this planning package.

## Implementation decisions (added during build)

Recorded as the build proceeds. Each follows the spec rule: change only with a documented reason, affected artifacts and migration implications.

| ADR | Decision | Reason | Consequence |
|---|---|---|---|
| 016 | Compose files and the Caddyfile live in `infra/`; shell scripts live in `scripts/`. | Resolves a conflict between `03-architecture` (everything in `infra/`) and `09-deployment` (scripts in `scripts/`). | Paths in runbooks follow this split. |
| 017 | Application may reference `Microsoft.EntityFrameworkCore` (abstractions, `DbSet`, async LINQ) but never a provider; there is no generic repository. | Use cases need `IQueryable`/`DbSet`; wrapping EF behind a repository adds code with no isolation benefit and the spec forbids it. | Providers (Npgsql), Identity and the DbContext implementation stay in Infrastructure. Enforced by `ArchitectureTests`. |
| 018 | One `AppDbContext` (Identity and domain tables, one migration chain), snake_case names via `EFCore.NamingConventions`. | Spec allows Identity in a separate context but a single context gives real foreign keys from every `owner_id` to the user row and one `migrate` step. | OpenIddict entities join the same context in T15. |
| 019 | TypeScript is pinned to 5.9.x, not the current 7.x. | `typescript-eslint` supports TypeScript below 6.1 and `openapi-typescript` requires 5.x; newer majors would break lint and generated API types. | Revisit when both tools support the newer major. |
| 020 | `InvariantGlobalization` is OFF; the runtime image is the chiseled `-extra` variant (ICU included); startup fails fast if NFKC normalization does not work. | With invariant globalization `string.Normalize` silently returns its input, which would break tag-name uniqueness (spec 04) without any error. Verified in T01. | Runtime image is slightly larger. A self-check runs at every start and in the unit tests. |
| 021 | PostgreSQL runs from Debian-based `postgres:17-bookworm`, not Alpine; tests use the same image. | Alpine's musl libc has no real locale support, so text ordering and dump/restore portability would differ from typical hosts. | Larger image, predictable collation. |
| 022 | CLI verbs and the web host resolve the environment identically (`ASPNETCORE_ENVIRONMENT`, then `DOTNET_ENVIRONMENT`, default Production). | Found in the T01 container smoke test: the generic host read only `DOTNET_ENVIRONMENT`, so `migrate` ran as Production while the app ran as Development. | Regression tests in `CliEnvironmentTests`. |
