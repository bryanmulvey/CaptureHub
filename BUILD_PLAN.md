# Capture Hub: Build Plan

Source: `capture-hub-spec` v1.0.0 (approved baseline, dated 2026-12-13). Plan written 2026-12-14.
Status: **plan only. No application code has been written, and nothing has been committed.**

---

## 1. Bottom line

- The spec is complete and internally consistent enough to build from. The spec's own validator passes (70 REST operations, 30 MCP tools, 37 features, 104 acceptance tests, 19 tasks).
- I will follow the spec's own 19-task backlog (T01 to T19) in its dependency order, grouped into the spec's five release gates (G0 to G4). I'm not inventing a different order.
- This sandbox can build and verify most of it: Node, Python, Docker (starts on demand, verified) and Playwright's Chromium are here. The .NET 10 SDK is not installed yet, but I confirmed it downloads.
- **Six acceptance tests cannot be passed from here.** They need a real Android phone or a real external MCP client (see section 8). The spec says that if those are blocked, the build is a *release candidate*, not "v1 verified". I will report those as blocked, never as passed.
- Everything here is a working plan for you to redirect. Section 7 lists the few decisions I need from you, each with the default I'll use if you say nothing.

---

## 2. What is being built

| Dimension | Count |
|---|---|
| Features (P0 / P1) | 37 (27 / 10), all release-blocking |
| REST operations | 70 under `/api/v1` |
| MCP tools | 30, tools only, Streamable HTTP at `/mcp` |
| Acceptance tests | 104: 68 integration, 13 e2e, 11 ops, 6 manual, 5 contract, 1 unit |
| Database tables | 19 domain tables, plus Identity, OpenIddict and Hangfire schemas |
| UI | 15 routes and 5 note views (list, board, grid, calendar, swipe), installable PWA |
| Stack | .NET 10 LTS, ASP.NET Core, EF Core + Npgsql, PostgreSQL 17, React + TS (strict) + Vite, Hangfire, OpenIddict, official C# MCP SDK, Caddy, Docker Compose |
| Hard exclusions | AI of any kind, URL scraping, SMS/email inbound, native app, collaboration, paid services |

---

## 3. What I checked

### 3.1 The spec

- Ran `scripts/validate-spec.py`: all checks pass. It is static only, so real OpenAPI validity and runtime conformance remain my job in T01.
- Read all 12 docs, the decisions register, the backlog, features, traceability and every acceptance test. The contracts (OpenAPI 168 KB, MCP catalog 172 KB) I analyzed structurally: operations, scopes, annotations, extensions. I did not read every schema line.
- Small issues found (none blocking, all handled in section 7):
  1. **Layout mismatch:** `03-architecture` puts `backup.sh`/`restore.sh` in `infra/`; `09-deployment` puts them in `scripts/`.
  2. **Three features are built early but validated later:** `SEC-002` (built T03, validated T14), `NTE-002` (T04 to T12), `CAP-002` (T06 to T12). Their tests *cannot* all pass at build time. I will track "built" and "validated" separately so nothing is claimed done early.
  3. **Scope enforcement is needed long before PATs exist.** The adversarial suite requires 401/403/404 checks "for every affected feature", but PAT issuance is T14. T03 therefore needs a test-only token handler (the backlog already hints at this: "token validation interface; mint/revoke in T14").
  4. The MCP protocol revision is not pinned; the spec delegates that to the T01 spike.

### 3.2 This sandbox

| Capability | State | Consequence |
|---|---|---|
| .NET SDK | **Not installed.** .NET 10 LTS (SDK 10.0.405, supported to Nov 2028) is downloadable; I confirmed the tarball URL returns 200 | Install in T01 and pin with `global.json` |
| Node / npm | 22.23.5 / 10.9.9 | OK for Vite, Vitest, Playwright |
| Docker | Daemon is off by default but starts. **Verified:** pulled `postgres:17-alpine`, ran it, reached it from the host on a mapped port, and `NULLS NOT DISTINCT` works. Compose v5.7.1 and buildx present | Testcontainers, Compose smoke tests and image builds are all feasible here. I stopped the daemon after probing |
| PostgreSQL | Client 16 only; server comes from the container | Use PG 17 via Testcontainers, as the spec requires |
| Playwright | Chromium present; the proxy allows the browser CDN host, but I have not downloaded a browser | Chromium covered. **Firefox (also required by the spec) is untested**, and I'll verify the install in T01 |
| `age` | Installed | Backup encryption is testable |
| Caddy, image scanner | Not installed | Caddy runs as a container; a scanner (e.g. Trivy) installs in T18 |
| Hardware | 4 cores, 15 GB RAM | **Larger than the 2 vCPU / 4 GiB target.** Performance tests must run the app under `docker --cpus=2 --memory=4g` or the numbers mean nothing |
| Android device / external MCP client | **None** | The six manual tests are blocked here (section 8) |
| Git | Empty repo, branch `claude/amazing-thompson-8omt42`, remote `bryanmulvey/CaptureHub` | See section 4 on commits |

### 3.3 Candidate dependency versions (from NuGet, 2026-12-14)

These are **candidates only**. T01 must prove they work together before they're locked, and the spec forbids preview packages without an ADR.

| Package | Latest stable seen | Note |
|---|---|---|
| ModelContextProtocol / .AspNetCore | 2.4.1 | Stable. Pin the MCP spec revision it supports in T01 |
| OpenIddict (AspNetCore, EF Core) | 7.10.1 | **8.0 is preview only. Stay on 7.x** |
| Hangfire.Core / Hangfire.PostgreSql | 1.8.25 / 1.21.1 | |
| EF Core / Npgsql provider | 10.0.16 / 10.0.4 | **EF 11 and Npgsql 11 are already out (.NET 11 is STS). The spec pins 10 LTS, so stay on 10.x** |
| NodaTime | 3.3.7 | |
| WebPush | 1.0.13 | |
| Testcontainers.PostgreSql | 4.17.0 | |

---

## 4. How I'll work

- **Order and tracking.** One dependency-ready task at a time, in the backlog order. After each task I update `planning/status.md` with the task ID, status, changed files, the exact commands run and their real results, open risks, and the next task. I won't mark anything complete because it compiles.
- **Built vs validated.** `status.md` gets two columns so deferred validations (section 3.1, item 2) are visible.
- **Commits.** The container is ephemeral, so work that isn't pushed can be lost. When you ask me to build, I'll commit per logical change on `claude/amazing-thompson-8omt42` and push at the end of every task. I won't open a pull request unless you ask. *Right now nothing is committed, including this file.*
- **Where the spec wins.** Where docs, contracts and tests disagree, the spec says to stop that task, write a decision record and reconcile. I'll do that rather than guess.
- **No scope drift.** No AI, paid services, telemetry or unapproved scope. New ideas go to a post-v1 list.
- **Stop at gate boundaries.** At the end of each gate (G0 to G4) I'll stop, show the evidence, and wait for your go-ahead before starting the next one. Gates G2 and G3 are where your involvement matters most (section 8).
- **Splitting the XL tasks.** T12, T13, T15 and T17 are big. I'll keep the backlog IDs but break each into reviewable slices (e.g. T12.1, T12.2) in `status.md`. That's my working breakdown, not a spec change.

---

## 5. The phased plan

Sizes are relative judgment (S/M/L/XL), not measured. The spec deliberately gives no calendar estimates, and I won't invent any.
"Validates" is the number of acceptance tests that must pass **at that task**, from `features.json`; the counts add up to the full 104.

### Gate G0: Foundation (T01 to T03)

**T01. Foundation and compatibility spikes** (L), validates 2 (`FND-001-A/B`)
- Repo skeleton per `03-architecture`: `src/CaptureHub.{Domain,Application,Infrastructure,Host}`, `src/web`, `tests/{Unit,Integration,Contract,E2E}`, `infra/`.
- Copy the spec into the repo (README, AGENTS, docs, contracts, planning, validator) and keep it in sync as I go.
- Reproducible builds: `global.json`, central package management with lock files, `npm ci`, `-warnaserror`, strict TypeScript, container digests pinned.
- `compose.dev.yaml` (app + PostgreSQL 17), `/health/live` and `/health/ready` (503 with no sensitive info).
- CI: GitHub Actions PR workflow, OpenAPI 3.1 validation, MCP catalog JSON Schema 2020-12 validation, a contract-drift check, and a **test-ID traceability checker** (every CSV test ID must map to a test, or be marked manual/blocked).
- **Spikes. Each one ends in working code or a written decision record, not just "it compiled":**
  1. .NET 10 + EF + Npgsql + Hangfire + PG 17 compatibility.
  2. **OpenIddict (authorization server) + MCP C# SDK (resource server), end to end:** auth-code + PKCE issuing audience-bound tokens that the SDK accepts, discovery metadata, `WWW-Authenticate` on 401, client registration approach, MCP revision pinned. This is the riskiest item in the project.
  3. PWA manifest plus a service-worker share-target POST handler under Vite.
  4. IndexedDB (Dexie) storing blobs, and its failure modes.
  5. Web Push (VAPID) against a fake transport.
  6. Caddy internal TLS inside Compose.

**T02. Identity, sessions, owner CLI** (M), validates 3 (`SEC-001-A/B/C`)
- ASP.NET Core Identity (Guid keys); cookie `HttpOnly; Secure; SameSite=Lax`, 12h idle / 7d absolute; CSRF bootstrap (`getCsrf`); `login`, `getSession`, `logout`, `changePassword` (invalidates all sessions).
- Lockout after 5 failures / 15 min; generic errors; login rate limit.
- Interactive CLI `owner create` / `owner reset-password` with secrets via stdin only, never argv. Login screen.

**T03. Owner-scoped persistence and authorization** (L), validates 0 here (`SEC-002` is validated at T14)
- Model conventions: `owner_id` on every table, composite `(owner_id, id)` uniques and composite FKs so cross-owner references are impossible at the schema level, plus bigint `version` on mutable aggregates.
- Defense in depth, my proposal: explicit owner predicates in use-case queries, *plus* an EF global query filter as a backstop. Owner ID always comes from the authenticated identity, never a request body.
- Scope policy generated from the contract's `x-required-scopes`; **test-only token handler** so scope tests run from T04 onward; Problem Details (RFC 9457) with a stable error-code catalog; ETag / `If-Match` (412, 428); idempotency-record infrastructure; injectable clock (NodaTime).
- **Cross-owner test harness that walks every OpenAPI operation** with foreign IDs. It grows automatically as operations land, so isolation is checked everywhere rather than only where I remember to.

### Gate G1: Core (T04 to T09)

**T04. Notes and lifecycle** (L), validates 3 (`NTE-001-A/B/C`)
- `createNote`, `getNote`, `updateNote`, `listNotes`, plus archive, trash, restore, purge. Active/archived/trash state machine, soft delete, 30-day retention, optimistic concurrency.
- Markdown editor with sanitized preview (allowlist; no raw HTML; unsafe links blocked), basic inbox, note detail with 412 conflict UI (server version and draft side by side).
- `NTE-002` is built here; its reminder-pausing tests complete in T12.

**T05. Tags and filtering** (M), validates 6
- Nested tags (depth 5, cycle rejection), NFKC + case-fold normalization, sibling uniqueness via `NULLS NOT DISTINCT`, delete with reparent, assignment replacement, AND / OR / include-descendants filtering, tag UI.

**T06. Capture pipeline** (L), validates 4 (`CAP-001`)
- `capture` and `getCaptureResult`, durable `CaptureLedger` dedup (survives purge), request fingerprinting, two parallel identical requests commit one note.
- Full deterministic parser (hashtags outside URLs/code/escapes, `#pin`, `#createlist`, `Add X to Y`, `Remind me…`) as a pure, heavily unit-tested and fuzzed function. List and reminder side effects plug in at T08 / T12; unrecognized input falls back to a normal note plus a warning.

**T07. Attachments** (L), validates 4 (`FIL-001`)
- `IBlobStore` on a private volume; stage then atomic move; SHA-256; atomic quota under an owner advisory lock; content sniffing (never trust MIME); safe download headers, no public URLs; multipart capture; reconciliation job that only deletes unreferenced files older than 24h.
- A fault-injection seam so `FIL-001-D` (DB failure after staging) is a real test.

**T08. Checklists** (M), validates 6
- Item CRUD, exact-permutation reorder, case-insensitive unique list titles, progress, `search_items` maintained in the same transaction; wire in `Add X to List` and `#createlist`; checklist UI with keyboard reorder.

**T09. Search and rules** (L), validates 7
- `websearch_to_tsquery('simple', …)` with GIN, filters, signed opaque cursors (tamper gives 400), safe snippets.
- Rule engine: conditions, non-backtracking regex (256 chars / 50 ms), priority and route semantics, side-effect-free preview, rules UI.
- I'll build the **10k / 25k-note seed generator here**, so the performance targets in T19 aren't a surprise.

*G1 exit:* authenticated end-to-end capture, ownership and race tests pass, baseline API usable.

### Gate G2: Mobile and time (T10 to T12)

**T10. Android PWA and share** (L), validates 5 (3 manual)
- Manifest (standalone, `start_url=/capture`, icons, maskable, shortcuts), versioned service worker (never caches authenticated reads), `share_target` POST handling into an IndexedDB draft, 303 to `/capture?draft=id`, quick-capture screen, manual-capture fallback.
- I'll write the manual Android checklist here.

**T11. Offline queue** (L), validates 4 (1 manual)
- Dexie queue partitioned by immutable owner ID; `clientMutationId` stored before any network call; sequential drain with backoff (1 to 60 s); correct behavior on 401 / 409 / 413 / 422 / 429 / 507 / 5xx; caps (100 entries, 100 MiB, 25 MiB per file); logout and account-switch protection; `/queue` screen. No fake durability: failures are shown.

**T12. Reminders and notifications** (XL), validates 19 (the biggest single validation load)
- Schedule engine in the Domain layer on NodaTime: once/daily/weekly/monthly, DST gap and overlap, month-end clamping, anchoring, missed-occurrence catch-up (fire the most recent if within 24h, otherwise skip).
- Due scan every 30 s using row locks and `UNIQUE(owner, reminder, due_at)`; **durable outbox** (15 s poll, `SKIP LOCKED`, leases, retries at 1m / 5m / 30m / 2h / 12h, then dead-letter); reminder API; capture grammar for reminders; in-app notification center; Web Push with encrypted subscriptions and a generic payload.
- Planned slices: T12.1 schedule engine and tests; T12.2 due scan and reminder API/UI; T12.3 outbox, notifications and push. The outbox core is reused by T16.

*G2 exit:* browser automation passes, deterministic clock tests and worker-restart tests pass, plus **your real-Android evidence**.

### Gate G3: Interface and power features (T13 to T17)

**T13. Views and settings** (XL), validates 12
- List, board (drag plus a keyboard menu), flexible grid (`manual_rank` midpoint ordering), calendar (92-day cap, owner time zone), swipe review; preferences and per-view config; light/dark themes, 200% zoom, reduced motion, axe scans. Planned slices: lists, board, grid, calendar, swipe, settings.

**T14. REST integration and PATs** (M), validates 6 (`SEC-002` plus `API-001`)
- PAT mint/revoke (cookie-only; hashed; 90-day default, 365 max; shown once), rate limits with 429 and `Retry-After`, **contract parity test across all 70 operations** (paths, methods, scopes, schemas, status codes), session-protected Swagger UI, curl and Tasker samples.

**T15. MCP server and OAuth** (XL), validates 6 (1 manual)
- OpenIddict flows with consent UI and scope display, grant list and revoke, CLI `oauth client add`, all 30 tools mapped onto the *same* use cases as REST (no HTTP loopback), `x-*` metadata stripped from `tools/list`, tool errors as `isError`, Origin validation, strict REST/MCP token separation.
- An automated test using the official MCP SDK client against the real server. The **manual real-client connection is yours** (section 8).

**T16. Webhooks** (L), validates 3
- Signed outbound events over the T12 outbox. **SSRF guard:** HTTPS only; resolve all A/AAAA records on *every* delivery; reject loopback, link-local, RFC1918, CGNAT and mapped IPv6; connect to the validated IP while preserving SNI; no redirects. Rotate, test, retry and delivery-status UI.

**T17. Import and export** (XL), validates 4
- Async ZIP export (manifest, `records.json` checked against `contracts/export-*.schema.json`, files by attachment ID, optional CSV with formula-injection neutralization and Markdown), under a consistent snapshot.
- Importer: preflight everything (zip traversal, bombs, duplicate IDs, hashes, foreign references, limits), remap IDs, one transaction under an owner lock, **zero partial writes on failure**. Rules import disabled, reminders paused.

*G3 exit:* contract parity, a working OAuth client, export/import round trip, SSRF tests.

### Gate G4: Release (T18 to T19)

**T18. Production ops and recovery** (L), validates 7
- Multi-stage Dockerfile (Node build, then dotnet publish, non-root, read-only root), production Compose + Caddy TLS, secrets via files, migrate-as-one-shot, CLI (`migrate`, `maintenance on/off`, `doctor`, `vapid generate`), `backup.sh` / `restore.sh` with `age`, retention jobs, diagnostics, runbooks, `.env.example`, `smoke.sh`.
- Backup restores a real attachment, a reminder and encrypted integration config to clean volumes; RPO/RTO are *measured*.

**T19. Full release verification** (L), validates 3
- Every one of the 104 test IDs mapped to evidence; benchmarks at 10k / 25k notes under 2 vCPU / 4 GiB (capture p95 < 750 ms server, search p95 < 500 ms); security review and dependency/image scan disposition; no-AI/no-telemetry network check; accessibility pass; changelog and install runbook.

---

## 6. Cross-cutting workstreams

1. **Contract-first.** TypeScript types are generated from `openapi.yaml` with a drift check in CI. MCP tools are registered *from* `mcp-tools.json`. Operation IDs and tool names are used exactly, and breaking v1 changes require an ADR.
2. **Table-driven adversarial suite** (from `10-testing.md`): for every operation, run unauthenticated (401), wrong scope (403), foreign ID (404), malformed/unknown-field input (400/422), stale or missing ETag (412/428), and missing CSRF (403). It is generated from the OpenAPI document so it can't silently skip an endpoint.
3. **Test-ID discipline.** Test names carry their acceptance IDs (e.g. `CAP_001_A`), and the traceability checker fails CI on any unmapped ID.
4. **No content in logs.** An integration test captures logs during note operations and asserts that no note text, tokens or filenames appear.
5. **Docs move with code.** Migrations, contracts, ADRs, runbooks and status are updated in the same change as the behavior.
6. **Real PostgreSQL always.** No in-memory EF substitute for anything that touches constraints, FTS, locking or transactions.

---

## 7. Decisions for you (and the default I'll use)

None of these block starting. I'd like a quick answer on the first before T01, because it's expensive to change after the namespaces exist.

| # | Question | My default if you don't answer |
|---|---|---|
| 1 | **Product name.** The spec calls "Capture Hub" a provisional working name. It's baked into namespaces (`CaptureHub.*`), the manifest and the OAuth issuer. | Keep **Capture Hub** (your repo is already called that) |
| 2 | **Layout mismatch:** compose/Caddy config in `infra/` (per 03) vs shell scripts in `scripts/` (per 09). | `infra/` for Compose, Caddyfile and `.env.example`; `scripts/` for `backup.sh`, `restore.sh`, `smoke.sh`, `init-owner.sh`. Recorded as ADR-016 |
| 3 | **License.** ADR-015 defaults to MIT but leaves publication to you. | I'll add nothing until you decide; I won't publish anything |
| 4 | **Which MCP client will you connect for the manual test**, and where will the server run (home LAN/VPN host or a public HTTPS endpoint)? Some hosted assistants cannot reach a LAN address at all. | I'll build against the official SDK client and MCP Inspector for automated evidence and mark the real-client test **blocked** until you tell me |
| 5 | **Parallelism.** The backlog is mostly a chain, but T07 / T08 and T15 / T16 are independent pairs. | Strictly sequential, one agent. I can fan out to parallel sessions if you want speed over simplicity, but I won't unless you ask |

---

## 8. What I cannot verify without you

The spec treats these as release blockers, so I will label them **BLOCKED**, not passed, until you do them.

| Test | What it needs | When |
|---|---|---|
| `PWA-001-A` | Install the PWA on a real Android Chrome; capture in at most 2 actions after typing | G2 |
| `PWA-002-A` | Share a URL, text, a screenshot and a PDF from real Android apps | G2 |
| `PWA-002-C` | Cancel a shared draft and force a storage failure; confirm honest status | G2 |
| `PWA-003-A` | Go offline on the phone, capture text and a file, restart, reconnect, and get exactly one note | G2 |
| `NOT-001-C` | Real Web Push on Android, with a click-through that opens the note | G2 |
| `MCP-001-A` | A real standards-compliant MCP client completing OAuth against your deployment | G3 |

**What this means in practice:**
- Your phone has to reach an HTTPS instance, and the sandbox is not reachable from it. You'll need to run the Compose stack on a host you control (home server, VPS or a VPN-reachable box) with a trusted certificate. I'll write the runbook and checklists; you run them on your device.
- To avoid finding problems late, I'd ask you to test on a real phone **at the end of G2** (not at the end of the project), then run the MCP connection at the end of G3.
- Everything else (the other 98 tests) I can run here with real evidence.

---

## 9. Ranked risks

1. **MCP + OAuth interoperability** (highest uncertainty). OpenIddict as authorization server and the MCP SDK as resource server must agree on audience binding, discovery and client registration, and client-registration rules differ by MCP revision. *Mitigation:* the T01 spike goes end to end, and I record the pinned revision and known client limits.
2. **Real-device behavior** (service-worker share-target with files, IndexedDB eviction, push). Desktop emulation can't prove it. *Mitigation:* early manual checklist, early deployable build, honest BLOCKED labels.
3. **Time arithmetic** (DST gaps and overlaps, month-end clamping, outage catch-up). *Mitigation:* NodaTime, a fake clock everywhere, the DST and clamping cases from `10-testing.md` as written tests, property tests.
4. **Data integrity under concurrency** (dedup races, file/DB atomicity, quota, lease recovery). *Mitigation:* constraints in the database, real PostgreSQL, parallel-request tests, fault injection, killed-worker tests.
5. **Sheer volume** (70 operations, 30 tools, 15 routes with accessibility requirements). *Mitigation:* vertical slices, splitting the four XL tasks, generated adversarial tests and types.
6. **Dependency churn** (.NET 11 / EF 11 / OpenIddict 8 preview already exist). *Mitigation:* stay on the spec's stable majors, lock everything, ADR for any exception.
7. **Performance on the target spec** (this machine is bigger than 2 vCPU / 4 GiB). *Mitigation:* benchmark under Docker resource limits from T09 onward, not only at the end.
8. **Ephemeral container.** *Mitigation:* commit and push at the end of every task.

---

## 10. Step 0: what happens when you say "go"

1. Install the .NET 10 SDK (10.0.405 or the current 10.0.x patch) and pin it in `global.json`. Start Docker when needed and stop it when I'm done.
2. Copy the spec files into the repo root, run `validate-spec.py` there, and make the first commit on `claude/amazing-thompson-8omt42`.
3. Start **T01**: skeleton, CI, and the six spikes, writing results into `docs/decisions/`.
4. Stop at the end of **G0** with real evidence in `planning/status.md`, and wait for your go-ahead on G1.
