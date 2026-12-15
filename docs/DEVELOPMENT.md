# Development guide

Everything here runs without a paid or external service. Live task status is in `planning/status.md`.

## Prerequisites

.NET SDK 10.0.405 (pinned in `global.json`), Node 22.23.x with npm, Docker with Compose v2+, Python 3.12+ (for the validators).

## Everyday commands

```bash
# Backend
dotnet restore CaptureHub.slnx --locked-mode
dotnet build CaptureHub.slnx -warnaserror
dotnet test tests/CaptureHub.Tests.Unit
dotnet test tests/CaptureHub.Tests.Integration   # needs Docker: starts PostgreSQL 17 via Testcontainers

# Frontend (src/web)
npm ci && npm run lint && npm run typecheck && npm test && npm run build
npm run api:types      # regenerate src/api/schema.d.ts from contracts/openapi.yaml (CI fails on drift)

# Contracts and traceability (pip install -r scripts/requirements.txt)
python scripts/validate-spec.py && python scripts/validate-contracts.py
python scripts/check-traceability.py --through T04

# Full stack in containers, with a smoke test
scripts/smoke.sh
# or by hand
scripts/dev-secrets.sh && scripts/build-image.sh && docker compose -f infra/compose.dev.yaml up -d --wait
```

The dev stack listens on `http://localhost:5080` (loopback only) with a throwaway database; its secrets live in `infra/secrets/dev` (git-ignored).

## Browser tests (Playwright)

They run against the real host serving the production web build, so build both first:

```bash
dotnet build src/CaptureHub.Host
(cd src/web && npm ci && npm run build)      # writes src/CaptureHub.Host/wwwroot, including sw.js
cd tests/E2E && npm ci && npm run e2e         # Chromium; the host starts itself on http://localhost:5081
```

`npm run e2e` runs `tests/E2E/run.sh`: it starts a throwaway `postgres:17-bookworm` container on a random loopback port,
applies migrations with the real `migrate` verb, creates three owners with the real `owner create` verb (random password,
passed on stdin: `E2E_OWNER`, `E2E_OWNER_2`, `E2E_OWNER_3`), runs Playwright, and removes the container. `auth-login.spec.ts`
changes the password of owner 2; a spec that needs a second owner uses owner 3 so it never depends on another spec's side effects. It needs Docker. Run a single spec with
`tests/E2E/run.sh specs/auth-login.spec.ts`. The login endpoint is rate limited per address (ADR-024) and the suite leaves that
on: a spec that needs a signed-in owner imports `test` from `tests/E2E/support/session.ts`, which signs each user in once per run and shares the cookies (a second owner: `signedInState(browser, baseURL, username)`). One sign-in per spec file ran into the limit when the capture spec was added.

`@playwright/test` is pinned to the version that matches the preinstalled Chromium. localhost counts as a secure
context, so service workers and IndexedDB behave as on HTTPS. Firefox is not installed in every environment; a missing
browser is reported as not run, never as passed.

## Adding an API operation (T03 pipeline)

Every REST operation is mounted by its contract operation ID, never by a hand-written route:

1. Change `contracts/openapi.yaml` first, then run `python3 -I scripts/generate-operation-catalog.py` (CI runs it with
   `--check`) and `cd src/web && npm run api:types`.
2. Write the handler in a feature class implementing `IEndpointModule` and mount it with
   `endpoints.MapOperation("<operationId>", handler)`. Route, verb, CSRF, anonymous/authenticated and scope rules come from
   the generated catalog; scopes are enforced before the handler runs.
3. In the handler, the owner is `IOwnerContext.OwnerId` (from the authenticated identity, never from a request).
   Every query still carries `OwnerId == owner.OwnerId`; the context's query filter is only a backstop. Missing and foreign
   objects are the same `404 not_found`.
4. Writes that declare `If-Match` use `Preconditions.Check` (428 missing, 400 malformed, 412 stale). Operations that accept
   `Idempotency-Key` look the key up after the owner-scoped lookup and before the precondition, and `Stage` the response in the
   same `SaveChanges` as the change.
5. Return errors with `Problems.Create(http, ProblemCodes.X)`. Add a code to `ProblemCodes` only with a test.
6. Run `dotnet test tests/CaptureHub.Tests.Integration --filter OperationWalker`. The walker reads the live route table and
   checks the new operation automatically. If it needs seed values for a path parameter it tells you which one to add to
   `OwnerSeed.Ids` / `SeedData`. Replace the matching test-only probe in `Support/ProbeEndpoints.cs` with the real handler
   (the notes operations have no probes any more; `ProbeEndpoints` keeps the ones whose features are still unbuilt). If the
   operation rejects an empty body, teach `IsolationWorld.SampleBody(operationId)` a valid one so the walker reaches the
   object lookup instead of stopping at validation.

Notes (T04) are the reference implementation: `Notes/NoteEndpoints.cs` (transport only) calls `INoteService`
(`Infrastructure/Notes/NoteService.cs`), which does the owner-scoped lookup, `If-Match`, lifecycle rules, idempotency and
audit in one unit of work. Lifecycle rules live in `Domain/Notes/NoteLifecycle.cs`; keep new rules there.

Tokens (`ch_<prefix>_<secret>`) are minted by T14. Until then tests mint them with `AuthHarness.MintTokenAsync`.

## Background jobs (T04 onward)

`BackgroundJobsHost` runs Hangfire inside the app process with PostgreSQL storage (schema `hangfire`) and one recurring job,
`maintenance` (hourly at minute 17, and once at start): it purges notes whose time in the trash is over
(`TRASH_RETENTION_DAYS`, 1 to 365, default 30) and expired idempotency records, bounded per run. `BackgroundJobsOptions`
(`Enabled`, `WorkerCount`, `PollingInterval`) is code-level configuration; integration tests turn the host off by default
(`HostFactory`) and `BackgroundJobsTests` run a real server with it on. Jobs reach other owners' data only through the explicit
`IgnoreQueryFilters()` paths (ADR-027).

## Owner accounts (operator CLI)

There is no sign-up. The operator creates owners, and every owner is fully isolated from the others:

```bash
# Production / Compose: -T so the password can be piped; omit -T to be prompted twice without echo.
printf '%s\n' "$PASSWORD" | docker compose run --rm -T app owner create alice
printf '%s\n' "$PASSWORD" | docker compose run --rm -T app owner reset-password alice
# Local: the same verbs through dotnet
dotnet run --project src/CaptureHub.Host -- owner create alice
```

The password is read from standard input only, never from arguments or the environment, and is never printed or logged.
Passwords need 14 to 1024 characters and must not contain the username. `reset-password` signs the owner out everywhere
and clears any lockout; the running app's in-memory throttle (ADR-024) can keep answering 429 for up to 15 minutes.
Exit codes: 0 done, 1 username taken or owner unknown, 2 usage or no password on stdin, 3 rejected username or password.

## HTTPS through Caddy (internal CA)

```bash
scripts/proxy-check.sh     # builds the stack with infra/compose.proxy.yaml, exports the local CA, runs 19 checks
```

The check never installs the CA anywhere. To use the stack from a browser, the owner exports the root certificate with
`docker compose cp proxy:/data/caddy/pki/authorities/local/root.crt .` and chooses where to trust it.

## Building behind a TLS-intercepting proxy

Build containers do not trust a proxy CA. Put the CA at `<dir>/ca-bundle.crt` and run
`CAPTUREHUB_BUILD_CA_DIR=<dir> CAPTUREHUB_BUILD_HOST_NETWORK=1 scripts/build-image.sh`.
The CA is trusted only inside build stages and never reaches the runtime image. TLS verification is never disabled.

## Database migrations

```bash
dotnet tool restore
dotnet tool run dotnet-ef migrations add <Name> --project src/CaptureHub.Infrastructure --startup-project src/CaptureHub.Infrastructure --output-dir Persistence/Migrations
```

Migrations are applied only by the explicit `migrate` command (never at app start). The app reports not-ready until the schema matches. Never reset a database to apply a migration.

## Conventions

Layering is enforced by `ArchitectureTests`. Acceptance tests carry their ID in the test name (`CAP_001_A_...`, or a title starting `CAP-001-A` in TypeScript); `check-traceability.py` ties them to `planning/acceptance-tests.csv`. Manual and ops tests need `docs/evidence/<ID>.md` with a `Result:` line.
