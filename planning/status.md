# Implementation status

Last updated at the end of gate G0 (T01 to T03). Everything below was run in this repository by the person or agent
who wrote the code, in the environment described under "Environment". Nothing is marked done on the strength of
compiling. "Built" and "validated" are tracked separately because three features are built before their
acceptance tests can pass (see BUILD_PLAN.md).

## Task table

| Task | Status | Built | Validated by | Evidence |
|---|---|---|---|---|
| T01 Foundation and compatibility spikes | **Done** | skeleton, build, health, migrations, image, Compose, CI, validators, six spikes | FND-001-A, FND-001-B | Commits 9129cfe..3b0ab22; `docs/evidence/FND-001-*.md`, `docs/decisions/spike-01..06-*.md`; reruns below |
| T02 Identity, sessions, owner CLI | **Done** | Identity, server-side sessions, CSRF, lockout, CLI, login UI | SEC-001-A, SEC-001-B, SEC-001-C | Commit af50ad6; 43 automated integration tests (A 4, B 30 incl. theory rows, C 9) plus 4 browser tests; reruns below |
| T03 Owner-scoped persistence and authorization | **Done (built); SEC-002 is validated at T14** | schema, owner filter, PAT authentication, scope policy, Problem catalog, ETag/If-Match, idempotency, audit table, isolation harness | none at this task, by plan | Changed files and commands below. The harness proves the mechanism with test-only probe handlers; SEC-002-A/B are validated at T14 against the real endpoints |
| T04 to T19 | Not started | | | |

## What T03 changed (files)

Schema and persistence: `src/CaptureHub.Domain/{IOwnedEntity,Notes/*,Preferences/*,Security/*}.cs`;
`src/CaptureHub.Infrastructure/Persistence/{OwnedModelConfiguration,AppDbContext}.cs` and migration
`20261214210507_AddOwnedSchema` (+ snapshot).
Contract-driven API: `scripts/generate-operation-catalog.py`, generated `src/CaptureHub.Application/Api/OperationCatalog.g.cs`,
`Api/{ProblemCodes,Preconditions,OperationAccess,Idempotency}.cs`, `Security/{IOwnerContext,ApiTokenValidation,ApiTokenFormat,ICorrelationContext}.cs`.
Host: `Api/{OperationEndpoints,OperationAccessMiddleware,MountedRoutes}.cs`, `Auth/PatAuthenticationHandler.cs`, changes to
`AppFactory.cs`, `Auth/{AuthConstants,AuthSetup,AuthEndpoints,CsrfMiddleware}.cs`, `Http/{Problems,RequestIdMiddleware,ServerRoutes,HostGuardMiddleware}.cs`.
Infrastructure services: `Security/{ApiTokenValidator,IdempotencyStore,DbAuditLog}.cs` (replaces `LoggerAuditLog`), owner creation
now also creates the owner's preferences row.
Tests: unit `ApiFoundationsTests.cs`; integration `Persistence/OwnedSchemaTests.cs`, `Isolation/{IsolationWorld,OperationWalkerTests,PipelineTests}.cs`,
`Support/{ProbeEndpoints,SeedData}.cs`, token minting in `AuthHarness`.
Docs/CI/scripts: ADR-027 to ADR-029, `docs/DEVELOPMENT.md` ("Adding an API operation"), `.github/workflows/ci.yml`
(operation-catalog check, browser job), `scripts/smoke.sh` (owner CLI + sign-in inside the container), `docs/decisions/versions.md`.

Defect found and fixed during G0 (regression tests exist): auth operations were mounted at `/auth/*` but the contract's server base is
`/api/v1`, so they are now `/api/v1/auth/*` (ADR-028). Idempotent replays were not byte-identical because the stored response was `jsonb`
(it reorders keys and rewrites whitespace) and an empty 204 body is not JSON; the column is `text` (ADR-029). Both were caught by the new tests.

## Verification run at the end of G0 (all in this repository, Linux container)

| Command | Result |
|---|---|
| `dotnet restore CaptureHub.slnx --locked-mode` | OK (lock files unchanged) |
| `dotnet build CaptureHub.slnx -warnaserror` | 0 warnings, 0 errors |
| `dotnet test tests/CaptureHub.Tests.Unit` | **167 passed**, 0 failed (96 at T02; +71: problem catalog, ETag/If-Match, operation access, token format, idempotency fingerprint, catalog sanity) |
| `dotnet test tests/CaptureHub.Tests.Integration` (real PostgreSQL 17 via Testcontainers) | **161 passed**, 0 failed on the final run (99 at T02; +62: 30 schema, 4 operation walker, 28 pipeline). An earlier full run had 1 failure, see risk R1 |
| `dotnet test tests/CaptureHub.Tests.Contract` | project has no tests yet (exit 0); contract validation is `scripts/validate-contracts.py` |
| `python3 -I scripts/generate-operation-catalog.py --check` | "operation catalog is current" (70 operations, 16 scopes) |
| `python3 -I scripts/check-traceability.py --through T03` | "TRACEABILITY OK through T03" |
| `cd src/web && npm run typecheck`, `npm run lint` (`--max-warnings 0`), `npm test`, `npm run api:check`, `npm run build` | all OK; **57 tests passed** |
| `cd tests/E2E && npm run e2e` (Playwright 1.63.0, headless Chromium, real host + throwaway PostgreSQL container) | **16 passed** (4 sign-in, 8 PWA/share-target, 4 storage) |
| `scripts/smoke.sh` (real image, Compose, PostgreSQL, owner CLI and sign-in inside the container) | **SMOKE OK, 30 checks passed, 0 failed** (image build, Compose up, readiness, hardening, `owner create` with the password on stdin, wrong password 401, sign-in with an HttpOnly Secure SameSite=Lax cookie, deny-by-default 401, logout without CSRF 403, database outage 503 and recovery, no password in logs or image metadata) |

Mutation checks (a test that cannot fail proves nothing). Each change was made, the relevant tests were run and failed, and the source was restored and diffed:
scope check disabled (walker fails), owner query filter removed (foreign-ID walker fails), CSRF requirement removed (route/verb and access walkers fail),
revoked tokens accepted (revoked-token case fails), If-Match staleness ignored (4 pipeline tests fail), idempotency fingerprint ignored (409 test fails).
At T02: session revocation on password change disabled (SEC-001-C fails), CSRF token validation disabled (5+ SEC-001-B tests fail).

## Acceptance-test status through G0

| Feature / test | Layer | State |
|---|---|---|
| FND-001-A, FND-001-B | ops | Validated (T01) |
| SEC-001-A, SEC-001-B, SEC-001-C | integration | Validated (T02), automated and passing |
| SEC-002-A, SEC-002-B | integration | **Built at T03, validated at T14.** The T03 harness already checks 404-for-foreign-IDs, no cross-owner leakage in lists, and 403-before-lookup with unchanged state, using probe handlers, not production endpoints |
| PWA-001-A, PWA-002-A, PWA-002-C, PWA-003-A, NOT-001-C, MCP-001-A | manual | **BLOCKED**: need a real Android device (Chrome install and share, push) or a real external MCP client. Spike evidence from desktop Chromium exists and is labelled as such; it is not a pass for these |
| OPS-001-A/B, OPS-002-A/B, OPS-003-C, MCP-001-C, QLT-001-A/B/C | ops | Not started (T15, T18, T19) |

## Open risks and caveats

- **R1 Intermittent spike failure.** `OAuthMcpSpikeTests.Protocol_revision_matrix_records_what_each_server_mode_and_client_pin_negotiates` (stateless server, client pinned to `2026-07-28`) failed once in the first full integration run and once in 6 repeated runs of the six-case class; 0 of 12 runs of the single case alone, and the final full run passed. The message is the SDK's "The server does not support the requested protocol version '2026-07-28' ... appears to require the initialize handshake". It is in the T01 spike host, not code T03 touched. It is not skipped or loosened. It must be understood before the MCP task (T15), where it would be a real interoperability risk.
- **R2 CI not run on GitHub.** The workflow gained two items (operation-catalog `--check`, a `browser` job) that were validated only as YAML. GitHub Actions are pinned to major tags, not commit SHAs. `scripts/proxy-check.sh` (Caddy) is not part of CI.
- **R3 Manual and device gates are open** (table above). Firefox was not run; Safari does not accept Secure cookies on http://localhost (ADR-025), so Safari development needs the Caddy HTTPS setup.
- **R4 Brute-force defence limits** are in ADR-024 (the in-memory per-username layer resets on restart). An audit-write failure is logged and does not fail the request (ADR-029).
- **R5 Deletion and retention are not built.** Owner deletion must remove audit events, preferences and owned rows in dependency order (restricting foreign keys are deliberate, ADR-027). Purging expired idempotency records and the capture ledger arrives with the background jobs (T04 onward; Hangfire is spiked, not wired).
- **R6 Deferred schema.** The search column (tsvector/`search_items`), reminders, rules, webhooks, outbox, transfer jobs, push subscriptions and view preferences belong to their own tasks and migrations. Identity tables keep Identity's PascalCase names (`AspNetUsers`) while ours are snake_case; cosmetic.
- **R7 Probe handlers are test-only** (`tests/CaptureHub.Tests.Integration/Support/ProbeEndpoints.cs`). The product has no note endpoints until T04. A mounted operation the walker cannot seed fails loudly, so the harness will not silently skip future endpoints.
- **R8 The contract test project is empty;** the E2E project has no ESLint config; `dotnet list package --vulnerable` and `npm audit` run in CI only and were not re-run for this report.

## Environment

Linux container, .NET SDK 10.0.405, Node 22.23.5, Docker 29.9.3 (daemon started by the agent for the tests), headless Chromium from the Playwright install. No Android device, no Firefox, no external MCP client, no GitHub Actions runner.

## Next task

**G1, T04 Notes and lifecycle** (notes, checklists, status machine, trash retention, optimistic concurrency, Markdown editor with sanitized preview, inbox).
Per the approved plan the build stops here at the end of G0 and waits for the owner's go-ahead.
