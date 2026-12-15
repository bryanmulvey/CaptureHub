# Implementation status

Last updated at the end of task T06 (gate G1 is in progress; G0 closed earlier). Everything below was run in this repository by the person or agent
who wrote the code, in the environment described under "Environment". Nothing is marked done on the strength of
compiling. "Built" and "validated" are tracked separately because three features are built before their
acceptance tests can pass (see BUILD_PLAN.md).

## Task table

| Task | Status | Built | Validated by | Evidence |
|---|---|---|---|---|
| T01 Foundation and compatibility spikes | **Done** | skeleton, build, health, migrations, image, Compose, CI, validators, six spikes | FND-001-A, FND-001-B | Commits 9129cfe..3b0ab22; `docs/evidence/FND-001-*.md`, `docs/decisions/spike-01..06-*.md`; reruns below |
| T02 Identity, sessions, owner CLI | **Done** | Identity, server-side sessions, CSRF, lockout, CLI, login UI | SEC-001-A, SEC-001-B, SEC-001-C | Commit af50ad6; 43 automated integration tests (A 4, B 30 incl. theory rows, C 9) plus 4 browser tests; reruns below |
| T03 Owner-scoped persistence and authorization | **Done (built); SEC-002 is validated at T14** | schema, owner filter, PAT authentication, scope policy, Problem catalog, ETag/If-Match, idempotency, audit table, isolation harness | none at this task, by plan | Changed files and commands below. The harness proves the mechanism with test-only probe handlers; SEC-002-A/B are validated at T14 against the real endpoints |
| T04 Notes and lifecycle | **Done; NTE-001-A, NTE-001-B and NTE-001-C pass** | note create/read/edit/archive/trash/restore/purge with ETag + If-Match + Idempotency-Key, cursor-paginated list, trash retention job (Hangfire), inbox/archive/trash UI, editor with sanitized Markdown preview and conflict panel | NTE-001-A, NTE-001-B, NTE-001-C | Commits 7fcd4d3, 3bff7ff, eda894f, bce6c2f, 4127853; commands and results below |
| T05 Tags and filtering | **Done; TAG-001-A, TAG-001-B, TAG-002-A, TAG-002-B and TAG-002-C pass; TAG-001-C is validated in part** | tag tree API (list, create, update, delete) with per-sibling uniqueness on NFKC + invariant lower-case, depth 5, cycle refusal, 500-tag limit, ETag/If-Match, idempotent create, children reparented and assignments removed on delete with every affected note's version bumped; tag filter on the note list (all/any, include child tags); `/tags` page, tag picker in the note editor, tag filter and tag chips on Inbox/Archive/Trash | TAG-001-A, TAG-001-B, TAG-002-A, TAG-002-B, TAG-002-C (integration, plus browser flows); TAG-001-C: reparent, collision, assignment removal and note version bump. **The "dependent rule disabled" part cannot be tested until rules exist and is validated at T09** | Commits a3f7b71 (backend), deb606c (web and browser tests) and the commit that adds this entry; commands and results below |
| T06 Capture pipeline and deterministic parser | **Done; CAP-001-A, B, C and D pass; the tag and `#pin` cases of CAP-002-A and CAP-002-B pass. CAP-002 as a feature is validated at T12, CAP-002-C then** | `POST /capture` and `GET /capture/{mutationId}` with a durable ledger (replay returns the original result, even after the note is purged; different content is 409), the pure hashtag and `#pin` parser, hashtag-created top-level tags (needs `tags:write`), explicit tags (needs `tags:read`), URL stored and never fetched, one transaction per capture with bounded retry for races; `/capture` page in the web app | CAP-001-A, CAP-001-B, CAP-001-C, CAP-001-D (integration, plus browser flows incl. a lost response retried once); CAP-002-A, CAP-002-B (integration, parser unit tests). **CAP-002-C (reminder-like text, invalid explicit reminder) cannot be tested before the reminder grammar exists and is validated at T12** | Commits be07f1c (backend), 85b48f5, aea46ba, f7c8a11, 81db321 (tests and web), 5b0a032 (ADR-034, browser spec), 5e6b1f1 (E2E) and the commit that adds this entry; commands and results below |
| T07 to T19 | Not started | | | |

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

## What T04 changed (files)

Domain/Application: `Domain/Notes/NoteLifecycle.cs` (state machine: only active notes pin; archive and trash clear the pin; restore returns an active, unpinned note), `Application/Notes/{NoteModels,NoteText}.cs`, `Application/Api/InstantJsonConverter.cs`.
Infrastructure: `Notes/{NoteService,NoteCursorCodec,TrashRetention}.cs`, `Jobs/{MaintenanceJobs,BackgroundJobsHost}.cs` (Hangfire with PostgreSQL storage, hourly `maintenance` job: trash retention per `TRASH_RETENTION_DAYS`, expired idempotency records, bounded batches), `DependencyInjection.cs`.
Host: `Notes/NoteEndpoints.cs` (8 operations by operation ID; strict PATCH parser; Idempotency-Key and If-Match handling).
Web: `src/notes/*` (client, provider, list page, editor page, conflict panel, confirm panel, Markdown preview with link allowlist), `api/csrf.ts`, router and shell changes.
Tests: unit `NoteRulesTests`; integration `Notes/{NoteWorld,NoteCrudTests,NoteLifecycleTests,NoteListTests,BackgroundJobsTests}.cs`, probes for notes removed from `Isolation/`, walker and pipeline tests updated; web `src/notes/*.test.*`; E2E `tests/E2E/specs/notes.spec.ts`.
Docs: ADR-030 to ADR-032, `docs/DEVELOPMENT.md`, `docs/decisions/versions.md` (react-markdown added, unused Hangfire.AspNetCore pin removed).

Defects found by this task's own tests and fixed (each has a regression test): the walker and pipeline tests needed valid bodies once real handlers replaced probes; a lone-surrogate escape is a 400 from the JSON reader, not a 422; the browser lifecycle test found that **opening a note after restoring it from the list showed a remembered archived copy** (stale status and version, so a save would have raised a false conflict) - the note query now keeps no copy once the editor closes and list actions drop the note's copy (ADR-032). Mutation checking showed `NoteLifecycle.IsExpired` was dead code duplicating the SQL retention predicate, so it and its unit test were deleted; the integration retention tests are what protect the real predicate.

## Verification run for T04 (all in this repository, Linux container)

| Command | Result |
|---|---|
| `dotnet build CaptureHub.slnx -warnaserror` | 0 warnings, 0 errors |
| `dotnet test tests/CaptureHub.Tests.Unit` | **201 passed**, 0 failed |
| `dotnet test tests/CaptureHub.Tests.Integration` (full run, real PostgreSQL 17, one process) | **239 passed, 1 failed** in 9 m 22 s. The failure is the known intermittent spike `OAuthMcpSpikeTests.Protocol_revision_matrix...(stateless: True, clientPin: "2026-07-28")` (risk R1, third observation, same case each time); the six matrix cases pass when run alone (6/6). Not skipped or loosened |
| `cd src/web`: `npm run lint` (`--max-warnings 0`), `npm run typecheck`, `npm run build`, `npm run api:check` | all clean |
| `cd src/web && npm test` | **109 passed** (13 notes client, 23 list/editor pages including the stale-copy regression test, 16 Markdown/link safety, 11 login, 8 auth client, 31 theme contrast, 5 storage errors, 2 router) |
| `tests/E2E/run.sh` (Playwright 1.63.0, headless Chromium, real host + PostgreSQL container) | **21 passed** (4 sign-in, 5 notes incl. NTE-001-C with `<script>`, `javascript:` and `data:` links and a tracking image, 8 PWA/share target, 4 storage) |
| `python3 -I scripts/check-traceability.py --through T04`; `python3 -I scripts/generate-operation-catalog.py --check`; `python3 scripts/validate-contracts.py` | TRACEABILITY OK through T04; operation catalog current; contracts valid (70 operations, 30 MCP tools). The validator needs `pip install -r scripts/requirements.txt` |

Mutation checks for T04 (source changed, tests run and failed, source restored from git): stale If-Match accepted (2 tests fail), archive keeping the pin (1), cursor owner check removed (1), owner predicate **and** query filter removed from `GetAsync` (3 fail: isolation walker, pipeline backstop, cross-owner CRUD), idempotency replay disabled (4), retention period dropped from the real predicate (2). The first attempt at the last one hit dead code, see above.

Not exercised: the trash retention job on a real clock (tests drive an injected clock and a real Hangfire server with `RecurringJobManager.Trigger`), HTTPS behaviour of the new pages (E2E runs on the http localhost origin), Firefox/Safari.

## What T05 changed (files)

Domain/Application: `Domain/Notes/TagTree.cs` (`TagRules`: name normalisation, colour check, limits; `TagTree`: depth, height, descendants, cycle guard, tree order), `Application/Tags/TagModels.cs` (`ITagService`, commands, results), `Application/Api/Idempotency.cs` (the request type moved out of the notes models and made reusable), `Application/Auditing/IAuditLog.cs` (`tag_deleted`), note list query gained `TagIds`, `TagMode`, `IncludeDescendants`.
Infrastructure: `Tags/{TagService,TagCursorCodec}.cs`, `Notes/NoteService.cs` (tag filter planning and application, tag part of the cursor's filter hash), `DependencyInjection.cs`.
Host: `Tags/TagEndpoints.cs` (4 operations by operation ID; strict PATCH parser that tells an absent `parentId` from `null`), `Http/RequestSupport.cs` (JSON body reading, `If-Match` and `Idempotency-Key` helpers shared with the note endpoints), `Notes/NoteEndpoints.cs` (only `q` is still refused), `AppFactory.cs`.
Web: `src/api/client.ts` (the shared transport: same-origin credentials, CSRF header, `If-Match`, `Idempotency-Key`, one CSRF refresh retry), `src/tags/*` (client, provider and list hook, `/tags` page, picker, filter, chip, tree helpers), `src/notes/{notesClient,NoteListPage,NotePage,useNoteFilter}.ts*`, `router.tsx`, `AppShell.tsx`, `theme.css`.
Tests: unit `TagRulesTests`; integration `Tags/TagTests.cs` (14 tests), isolation harness and probes updated (a permanent probe route, `/__probe/forgetful`, reads notes and tags with no owner predicate); web `src/tags/*.test.*`, `src/notes/NoteTags.test.tsx`; E2E `tests/E2E/specs/tags.spec.ts`, `run.sh` creates a third owner.
Docs: ADR-033 (and ADR-030 marked as closed for the tag filter), `docs/DEVELOPMENT.md` (E2E owners).

Defects found by this task's own tests and fixed (the browser and unit tests that found them stay as regression tests): the cycle check passed its first mutation check because the depth limit masked it, so shallow-cycle cases (self, child, grandchild) were added; **the filter checkboxes lagged behind the address** (a controlled input that waited for the navigation flickered back, and Playwright's `check()` rejected it), so the page now keeps its own copy of the filter and mirrors it to the address (the address still wins when something else changes it: a link, the browser's back button, the Inbox link); **the filter panel closed itself when the last ticked tag was unticked**; focus after a create ran while the input was still disabled by the pending render (now an effect); an E2E spec that signed in as owner 2 failed in the full run because `auth-login.spec.ts` changes that owner's password, so the suite now creates a third owner. Accessible names: `Edit<span hidden> name</span>` lost its space in the accessibility tree, so the space sits outside the hidden span.

## Verification run for T05 (all in this repository, Linux container)

| Command | Result |
|---|---|
| `dotnet build CaptureHub.slnx -warnaserror` | 0 warnings, 0 errors |
| `dotnet test tests/CaptureHub.Tests.Unit` | **237 passed**, 0 failed (+36: tag rules, tree, patch parser) |
| `dotnet test tests/CaptureHub.Tests.Integration --filter "FullyQualifiedName~Tags\|FullyQualifiedName~Isolation\|FullyQualifiedName~Notes"` (real PostgreSQL 17) | **125 passed**, 0 failed in 6 m 18 s. **The full integration suite was not rerun at T05** (it takes about 10 minutes and the other classes did not change); it is a gate at the end of G1 |
| `cd src/web`: `npm run lint` (`--max-warnings 0`), `npm run typecheck`, `npm run build`, `npm run api:check` | all clean |
| `cd src/web && npm test` | **167 passed** (+58: 7 tags client, 6 tree helpers, 18 tags page, 23 tag picker and list filter incl. back button, Inbox link, deleted tag and the panel staying open, 3 filter-address hook, 1 notes client query string; the existing page tests only changed to expect the filter argument). Six full runs in a row passed, after one racy test of mine was fixed (below) |
| `tests/E2E/run.sh` (Playwright 1.63.0, headless Chromium, real host + PostgreSQL container) | **27 passed** (+6 tags: tree build/rename/move, duplicate sibling, tagging and filtering with and without children, no sideways scrolling at 360 px on the tags page, the open filter and the editor, delete with reparent and note updates, a second owner) |
| `python3 -I scripts/check-traceability.py --through T05`; `python3 -I scripts/generate-operation-catalog.py --check`; `python3 scripts/validate-contracts.py` | TRACEABILITY OK through T05; operation catalog current; contracts valid (70 operations, 30 MCP tools). The OpenAPI contract did not change at T05 |

Mutation checks for T05 (source changed, tests run and failed, source restored from git): cycle check removed (fails once the shallow-cycle cases exist), depth limit removed, children not moved up on delete, include-descendants ignored, tag mode ignored, note versions not bumped on tag delete, tag list without the owner predicate (caught by the other-owner test), `If-Match` ignored on tag update (caught by the PATCH test; the EF concurrency token also backstops the race).

Web mutation checks for T05 (committed first, mutated, tests run, restored with `git checkout`): a parent choice that allows a tag's own descendants (4 tests fail), one that ignores the depth limit (1), the client dropping `tagMode` (2), the editor never sending `tagIds` (2), a changed tag not counting as an unsaved change (5), the tags page sending the wrong version (2). **One survived**: removing the guard in `useNoteFilter` that skips a navigation to the address already shown left a stale "waiting to come back" entry that made a later link to that address ignored; no test noticed, so a hook test was written and the mutation now fails it.

One test of mine was racy, not the product: "follows the browser's back button" waited for text ("Filter by tag (1 selected)") that was already on screen before the navigation it was waiting for, so it failed in about a third of runs. It now waits for the list request that proves the navigation was applied (12 runs of the two filter test files and 6 full web runs, no failure). It is recorded here because a flaky test is a defect to explain, not to retry past.

Not exercised: more than 500 tags through the browser (the limit is a unit and integration case; the page shows the limit message in a component test), drag-and-drop ordering (not built), Firefox/Safari, a screen reader (labels, groups and live regions were checked through the accessibility tree in Chromium and Testing Library only).

## What T06 changed (files)

Domain: `Capture/CaptureParser.cs` (`CaptureParser.Parse`: the pure grammar; `ParsedCapture.BuildBody`; `CaptureWarningCodes`).
Application: `Capture/CaptureModels.cs` (intents, limits, `CaptureCommand`, results, `ICaptureService`, `CaptureFingerprint`), `Api/ProblemCodes.cs` (`mutation_id_reused`).
Infrastructure: `Capture/CaptureService.cs` (ledger lookup, validation, hashtag planning, one `SaveChanges`, retry on unique/foreign-key violations), `DependencyInjection.cs`.
Host: `Capture/CaptureEndpoints.cs` (`capture` and `getCaptureResult` by operation ID; source from the credential, scopes passed to the use case, `Location` and `ETag`), `AppFactory.cs`.
Web: `src/capture/*` (client, provider, `/capture` page, failure wording, test helpers), `router.tsx`, `AppShell.tsx` (nav link), `theme.css`.
Tests: unit `CaptureParserTests` (66 rows) and the problem-code catalog; integration `Capture/CaptureTests.cs` (40 rows) and the isolation harness (each seeded owner now has a ledger entry, `mutationId` is a seeded path value, the mounted-operation list grew by two); web `src/capture/*.test.*` (14); E2E `specs/capture.spec.ts` (5), and `support/session.ts` (one sign-in per user for every spec).
Docs: ADR-034 (every capture rule, the deviations from the spec's wording, and what is deferred), `docs/DEVELOPMENT.md` (E2E sign-in).

Defects and findings from this task's own tests and reading (each stays covered by a test): the spec's capture scope rule (spec 08: explicit tags need `tags:read`, a hashtag that creates a tag needs `tags:write`, otherwise the text stays and a warning is returned) was first missed and was implemented when the tests were written (`CAP_001_choosing_tags...`, `CAP_002_without_tags_write...`); the first hashtag-created tag got sort order 1 where the tag API gives 0 (found by `CAP_002_A_a_hashtag_creates...`); a `clientCapturedAt` with a UTC offset was rejected as malformed because the shared instant converter accepts only UTC, although the contract says RFC 3339 `date-time` (now parsed offset-aware, covered by `CAP_001_C_a_replay_through_another_route...`); the E2E suite hit the login rate limit (10 a minute per address) when a fifth spec file added a sign-in, which refused the second owner's sign-in in the tags spec, so sign-in is now shared (`support/session.ts`) instead of the limit being raised.

## Verification run for T06 (all in this repository, Linux container)

| Command | Result |
|---|---|
| `dotnet build CaptureHub.slnx -warnaserror` | 0 warnings, 0 errors |
| `dotnet test tests/CaptureHub.Tests.Unit` | **303 passed**, 0 failed (+66: parser) |
| `dotnet test tests/CaptureHub.Tests.Integration` (**the whole suite**, real PostgreSQL 17; the filter `~Capture` also matched the `CaptureHub` namespace) | **294 passed**, 0 failed in 11 m 30 s. This includes the 40 capture tests, the isolation walkers over the two new operations, and the spike test of risk R1, which passed in this run |
| `cd src/web`: `npm run lint` (`--max-warnings 0`), `npm run typecheck`, `npm run build`, `npm run api:check` | all clean |
| `cd src/web && npm test` | **181 passed** (+14: 4 client, 10 page: fields and hint, a capture with title, link and tags, warnings, tag list refresh, field errors kept next to the field, mutation ID reuse and change, tags-only change, Ctrl+Enter, double-send guard, session end) |
| `tests/E2E/run.sh` (Playwright 1.63.0, headless Chromium, real host + PostgreSQL container) | **32 passed** (+5 capture: hashtag capture end to end, first-word `#pin`, a blank capture refused next to the field, **a response lost in transit retried with the same mutation ID and exactly one note in the inbox**, no sideways scrolling at 360 px). A first run had one failure (the login rate limit, above); the fix was to share sign-ins, not to relax the limit |
| `python3 -I scripts/check-traceability.py --through T06`; `python3 -I scripts/generate-operation-catalog.py --check`; `python3 scripts/validate-contracts.py` | TRACEABILITY OK through T06; operation catalog current; contracts valid (70 operations, 30 MCP tools). The OpenAPI contract did not change at T06 |

Mutation checks for T06 (every file committed first; source changed, tests run, source restored with `git checkout`):
- **Parser (15):** 8 caught at once; 5 **survived** (URL exclusion, inline-code exclusion, a URL ending at `>`, trimming the body, backslash-escaped backticks: the `#` in those tests was never allowed to start a tag anyway) and 2 did not compile. Tests with a `#` after `(`, `[`, `"` and a tag-looking word with spaces on both sides inside code were added, the two others were rewritten; all 7 are caught now.
- **Capture service and endpoint (20):** dedup ignoring a different fingerprint, no retry after a lost race, `tags:read` not enforced, `tags:write` not enforced, original text replaced by the body, URL appended twice, a hashtag-only capture losing its text, the note intent still parsing, an explicit tag duplicated by a hashtag, the body limit after appending the URL, the storable-text check, the URL scheme check, the URL whitespace check, the per-capture tag limit, a replay without `Location`, a replay with the original version as `ETag`, a fingerprint that ignores the intent, depends on tag order, includes the source, or trims the text: **all 20 caught** (one first attempt did not compile and was redone). An earlier run of the same list over the whole capture class took about five minutes per mutation and was abandoned for targeted filters, with no result lost that mattered.
- **Web (20):** 17 caught; 3 **survived**: the mutation ID ignoring the tag set and the double-send guard (two tests were added; both caught now) and invalidating the note lists after a capture (removed instead: the lists already read again whenever they are opened, so the line did nothing observable).

Not exercised: files in a capture (T07), checklist and reminder captures (T08, T12: they answer 422 "not available yet", which is tested), rules (T09), the Android share sheet and an external MCP client (BLOCKED, below), Firefox/Safari, more than a few hundred tags through the browser, a screen reader (labels, descriptions and live regions were checked through the accessibility tree in Chromium and Testing Library only).

## Acceptance-test status through G0 (T04 to T06 additions are in the task table)

| Feature / test | Layer | State |
|---|---|---|
| FND-001-A, FND-001-B | ops | Validated (T01) |
| SEC-001-A, SEC-001-B, SEC-001-C | integration | Validated (T02), automated and passing |
| SEC-002-A, SEC-002-B | integration | **Built at T03, validated at T14.** The T03 harness already checks 404-for-foreign-IDs, no cross-owner leakage in lists, and 403-before-lookup with unchanged state, using probe handlers, not production endpoints |
| PWA-001-A, PWA-002-A, PWA-002-C, PWA-003-A, NOT-001-C, MCP-001-A | manual | **BLOCKED**: need a real Android device (Chrome install and share, push) or a real external MCP client. Spike evidence from desktop Chromium exists and is labelled as such; it is not a pass for these |
| OPS-001-A/B, OPS-002-A/B, OPS-003-C, MCP-001-C, QLT-001-A/B/C | ops | Not started (T15, T18, T19) |

## Open risks and caveats

- **R1 Intermittent spike failure (3 observations).** `OAuthMcpSpikeTests.Protocol_revision_matrix_records_what_each_server_mode_and_client_pin_negotiates` (stateless server, client pinned to `2026-07-28`) failed once in the first full integration run and once in 6 repeated runs of the six-case class; 0 of 12 runs of the single case alone, and the final full run passed. The message is the SDK's "The server does not support the requested protocol version '2026-07-28' ... appears to require the initialize handshake". It failed a third time in the full T04 integration run (again only `stateless: True, clientPin: "2026-07-28"`, again passing when the six cases run alone). Every observation was in a full run, never alone, so load or cross-test interference is the leading hypothesis (the spike tests are not in the PostgreSQL collection and run concurrently with it); that is unverified. It is in the T01 spike host, not code T03 or T04 touched. It is not skipped or loosened. It must be understood before the MCP task (T15), where it would be a real interoperability risk.
- **R2 CI not run on GitHub.** The workflow gained two items (operation-catalog `--check`, a `browser` job) that were validated only as YAML. GitHub Actions are pinned to major tags, not commit SHAs. `scripts/proxy-check.sh` (Caddy) is not part of CI.
- **R3 Manual and device gates are open** (table above). Firefox was not run; Safari does not accept Secure cookies on http://localhost (ADR-025), so Safari development needs the Caddy HTTPS setup.
- **R4 Brute-force defence limits** are in ADR-024 (the in-memory per-username layer resets on restart). An audit-write failure is logged and does not fail the request (ADR-029).
- **R5 Deletion and retention are not built.** Owner deletion must remove audit events, preferences and owned rows in dependency order (restricting foreign keys are deliberate, ADR-027). Expired idempotency records are purged by the T04 maintenance job. The capture ledger is kept until its owner is deleted (data model, ADR-034): that is what lets a replay after a purge return the original IDs, so it has no purge job.
- **R6 Deferred schema.** The search column (tsvector/`search_items`), reminders, rules, webhooks, outbox, transfer jobs, push subscriptions and view preferences belong to their own tasks and migrations. Identity tables keep Identity's PascalCase names (`AspNetUsers`) while ours are snake_case; cosmetic.
- **R7 Probe handlers are test-only** (`tests/CaptureHub.Tests.Integration/Support/ProbeEndpoints.cs`). The notes probes were replaced by the real endpoints at T04 and the tag probes at T05; probes remain only for operations whose features are unbuilt (`deleteChecklistItem`, `getPreferences`, `listTokens`), plus one permanent route outside the API base that deliberately forgets its owner predicate to prove the backstop. A mounted operation the walker cannot seed fails loudly, so the harness will not silently skip future endpoints.
- **R9 Shared items do not reach the capture page yet.** The service worker already redirects a share to `/capture?draft=<id>` and stores the draft in IndexedDB (T01 spike, browser-tested). The new capture page ignores `draft`, so a shared item opens an empty form and its draft stays in IndexedDB untouched until T10 builds the queue and the draft picker. Before T06 that URL was a 404 page, so nothing regressed, but the share flow is not usable end to end, and it needs an Android device to be checked at all (PWA-002-A and C stay BLOCKED).
- **R10 Capture grammar is partial on purpose** (ADR-034): `Add X to Y` and `Remind me …` are plain text until T08 and T12, `#createlist` is reserved and falls back to a plain note with a warning, a hashtag needs a letter (`#123` stays text) and only Basic Multilingual Plane letters are recognised. Under extreme contention (more than three lost races in a row) a capture answers 409 "send it again", which the web page and any client with the same mutation ID can retry safely.
- **R8 The contract test project is empty;** the E2E project has no ESLint config; `dotnet list package --vulnerable` and `npm audit` run in CI only and were not re-run for this report.

## Environment

Linux container, .NET SDK 10.0.405, Node 22.23.5, Docker 29.9.3 (daemon started by the agent for the tests), headless Chromium from the Playwright install. No Android device, no Firefox, no external MCP client, no GitHub Actions runner.

## Next task

**T07 Attachments**, then T08 and T09. Per the approved plan the build stops at the end of G1 (T09) and waits for the owner's go-ahead for G2.
