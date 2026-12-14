# 02 | Feature inventory, user stories and acceptance criteria

Canonical source: `planning/features.json`; individual test cases in `planning/acceptance-tests.csv`. Every feature below is in scope for v1. P0 core, P1 full-release requirement. Early tasks may implement branches that validate in a later task; no release gate may claim missing behavior is complete. Normative details are in referenced numbered docs.

## FND-001 | Reproducible application foundation
**P0** | Build T01 | Validate T01 | Spec: 03-architecture;09-deployment

As an owner, I want a maintainable local deployment.

Acceptance criteria:
- **FND-001-A** (ops): Given Fresh repo and compatible Docker; when Run locked restore/build and Compose dev startup; then App and PostgreSQL start; readiness succeeds; dependency versions recorded.
- **FND-001-B** (ops): Given DB absent or incompatible; when Request readiness; then 503; no sensitive info.

## SEC-001 | Owner identity and session
**P0** | Build T02 | Validate T02 | Spec: 08-security

As an owner, I want secure personal access without public signup.

Acceptance criteria:
- **SEC-001-A** (integration): Given Owner created via CLI; when Login with valid credentials and CSRF; logout; then Secure cookie, owner session, then 401.
- **SEC-001-B** (integration): Given Valid account; when Attempt repeated wrong passwords; omit CSRF; then Generic error, lockout/rate limit; CSRF write denied.
- **SEC-001-C** (integration): Given Two sessions; when Change password; then Both old sessions invalid; new password works.

## SEC-002 | Ownership and scoped access
**P0** | Build T03 | Validate T14 | Spec: 08-security;04-data-model

As an owner, I want prevent another account or token from reading private data.

Acceptance criteria:
- **SEC-002-A** (integration): Given Owners A/B, B owns objects; when A requests B note/item/tag/reminder/file through direct and nested IDs; then 404, no B data; scoped lists only A.
- **SEC-002-B** (integration): Given PAT lacks write scope; when Call write endpoint; then 403 before object lookup; unchanged state.
- **SEC-002-C** (integration): Given Cookie session; when POST without antiforgery; then 403; no change.

## NTE-001 | Note CRUD
**P0** | Build T04 | Validate T04 | Spec: 04-data-model;05-business-rules;07-ux

As an owner, I want store and edit plain text or Markdown notes.

Acceptance criteria:
- **NTE-001-A** (integration): Given Authenticated owner; when Create note, retrieve, edit with current ETag; then Original saved; version increments; body exact.
- **NTE-001-B** (integration): Given Two editors at version 1; when Save A, then save B with 1; then 412 for B; no lost edit.
- **NTE-001-C** (e2e): Given Note contains script and javascript link; when Render preview; then No script executes; unsafe link blocked.

## NTE-002 | Pin, complete, archive, restore and trash
**P0** | Build T04 | Validate T12 | Spec: 05-business-rules

As an owner, I want review and recover notes without accidental data loss.

Acceptance criteria:
- **NTE-002-A** (integration): Given Active pinned note with reminder; when Archive then restore; then Pin cleared, reminder paused, active after restore.
- **NTE-002-B** (integration): Given Trashed note; when Restore then attempt permanent purge; then Restore works; active purge denied 409.
- **NTE-002-C** (integration): Given Trash older than retention; when Run purge job; then Metadata removed and file deletion queued; ledger retained.

## TAG-001 | Nested tags
**P0** | Build T05 | Validate T05 | Spec: 04-data-model;05-business-rules

As an owner, I want organize notes using reusable categories.

Acceptance criteria:
- **TAG-001-A** (integration): Given Root Home; when Create child Repairs, rename, move; then Correct tree, uniqueness and color persisted.
- **TAG-001-B** (integration): Given Depth 5 tree; when Create depth 6, cycle or sibling duplicate; then 422 or 409; no change.
- **TAG-001-C** (integration): Given Tag with children and dependent rule; when Delete tag; then Reparent if no collision; remove assignments; rule disabled.

## TAG-002 | Tag assignment and filtering
**P0** | Build T05 | Validate T05 | Spec: 05-business-rules

As an owner, I want find notes using several categories.

Acceptance criteria:
- **TAG-002-A** (integration): Given Notes tagged A, B and both; when Filter A+B all then any; then Only both for all; union for any.
- **TAG-002-B** (integration): Given Parent P child C; when Filter P with and without descendants; then Child-only note included only with expansion.
- **TAG-002-C** (integration): Given Note tagged A; when Assign B explicitly with current version; then Tags match supplied replacement; version increments.

## CAP-001 | Universal capture and original text
**P0** | Build T06 | Validate T06 | Spec: 05-business-rules;06-api-mcp

As an owner, I want save information in one submission without classification.

Acceptance criteria:
- **CAP-001-A** (integration): Given Authenticated owner; when Submit text and URL without tags; then One active note, original text preserved, URL no network fetch.
- **CAP-001-B** (integration): Given Blank text and no file/title/URL; when Submit capture; then 422; no note.
- **CAP-001-C** (integration): Given Same clientMutationId twice concurrently; when Submit identical requests; then One note; both return original result.
- **CAP-001-D** (integration): Given Committed mutation ID; when Replay different text or after purge; then Different 409; identical original IDs after purge.

## CAP-002 | Hashtags and command parsing
**P0** | Build T06 | Validate T12 | Spec: 05-business-rules

As an owner, I want use predictable shorthand without opening settings.

Acceptance criteria:
- **CAP-002-A** (integration): Given No home tag; when Capture Buy batteries #home and #pin example; then Tag created, original retained; pin command no tag.
- **CAP-002-B** (integration): Given Text contains URL fragment, code, escaped hash; when Capture text; then No false hashtag; explicit note intent skips parser.
- **CAP-002-C** (integration): Given Invalid reminder-like text; when Capture auto intent; then Raw note saved, warning; explicit invalid reminder -> 422.

## FIL-001 | Private attachment storage
**P0** | Build T07 | Validate T07 | Spec: 04-data-model;08-security

As an owner, I want save screenshots, PDFs and files with notes.

Acceptance criteria:
- **FIL-001-A** (integration): Given Valid image/PDF and note; when Upload and download as owner; then Bytes/hash match; no public URL; note version increments.
- **FIL-001-B** (integration): Given File exceeds size or owner quota; when Upload; then 413 or 507; no orphan reference.
- **FIL-001-C** (integration): Given Malicious path and HTML file; when Upload and view/download; then No path traversal or executable inline content.
- **FIL-001-D** (integration): Given DB transaction fails after staging; when Inject fault then reconcile; then No note reference; orphan removed safely.

## LST-001 | Checklists and progress
**P0** | Build T08 | Validate T08 | Spec: 05-business-rules;07-ux

As an owner, I want maintain reusable lists with individual completion.

Acceptance criteria:
- **LST-001-A** (integration): Given Named checklist; when Add two items, complete one, reorder, delete; then Progress accurate, order stable, note version advances.
- **LST-001-B** (integration): Given Existing list title case-insensitive; when Create duplicate; then 409; original unchanged.
- **LST-001-C** (integration): Given Stale version or reorder missing ID; when Submit reorder; then 412 or 422; no partial reorder.

## LST-002 | List capture shorthand
**P0** | Build T08 | Validate T08 | Spec: 05-business-rules

As an owner, I want append items from a quick text entry.

Acceptance criteria:
- **LST-002-A** (integration): Given Active Groceries list; when Capture Add milk to Groceries; then Appends exactly one item; returns item/list IDs.
- **LST-002-B** (integration): Given Missing target list; when Capture Add milk to Groceries; then Raw note saved with list_not_found.
- **LST-002-C** (integration): Given No list exists; when Capture #createlist Groceries followed by - Milk; then Creates list with item; duplicate title rejected.

## SRC-001 | Full-text and filter search
**P0** | Build T09 | Validate T09 | Spec: 05-business-rules;04-data-model

As an owner, I want retrieve saved information using text and filters.

Acceptance criteria:
- **SRC-001-A** (integration): Given Seed note bodies/title/item text with known phrases; when Search quoted phrase, date/status/type/tag filters; then Correct scoped matches; archived excluded by default.
- **SRC-001-B** (integration): Given 31 equal timestamp matches; when Page limit 30 then cursor; then Stable no duplicates in unchanged data.
- **SRC-001-C** (integration): Given Tampered cursor or changed filters; when Request next page; then 400; no arbitrary query execution.

## RUL-001 | Deterministic rules and preview
**P1** | Build T09 | Validate T09 | Spec: 05-business-rules

As an owner, I want auto-organize new captures without AI.

Acceptance criteria:
- **RUL-001-A** (integration): Given Two enabled matching rules; when Preview and capture matching text; then Preview no writes; union tags; priority first route; pin OR.
- **RUL-001-B** (integration): Given Route rule matches with attachment or explicit note; when Capture; then Note saved, no unintended list append; warning where applicable.
- **RUL-001-C** (integration): Given Invalid regex or foreign tag; when Save rule; then 422/404; no rule persisted.
- **RUL-001-D** (integration): Given Rule deleted target or regex timeout; when Capture; then Other valid rules run; warning; content retained.

## PWA-001 | Installable responsive web app
**P0** | Build T10 | Validate T10 | Spec: 07-ux;01-product

As an owner, I want open quick capture on Android and desktop.

Acceptance criteria:
- **PWA-001-A** (manual): Given Trusted HTTPS and Android Chrome; when Install and launch app; then Standalone launcher opens capture; save text <=2 app actions after typing.
- **PWA-001-B** (e2e): Given 360px and desktop viewport; when Navigate capture/inbox/editor with keyboard; then No layout overflow except board; visible focus and labels.

## PWA-002 | Android share target
**P0** | Build T10 | Validate T10 | Spec: 07-ux

As an owner, I want share links, text, screenshots and PDFs into capture.

Acceptance criteria:
- **PWA-002-A** (manual): Given Installed PWA on Android; when Share URL, selected text, screenshot and PDF from real apps; then Share target opens prefilled draft; save once persists all data.
- **PWA-002-B** (e2e): Given Unsupported share target; when Use capture paste/upload fallback; then Same capture outcome without OS share.
- **PWA-002-C** (manual): Given Shared draft; when Cancel or storage failure; then No server note; honest failure/status.

## PWA-003 | Durable offline capture queue
**P0** | Build T11 | Validate T11 | Spec: 07-ux;05-business-rules

As an owner, I want capture ideas without network and sync reliably.

Acceptance criteria:
- **PWA-003-A** (manual): Given Previously signed-in installed PWA; when Go offline, submit text/file, restart, reconnect; then Queued persisted, exactly one server note; acknowledgment removes local copy.
- **PWA-003-B** (e2e): Given Queue owner A, auth switches to B; when Attempt drain; then No replay as B; A draft retained.
- **PWA-003-C** (e2e): Given 401/429/422/507 or network failure; when Drain pending queue; then Correct pause/backoff/actionable failure; no silent loss.
- **PWA-003-D** (e2e): Given Queue reaches storage limit; when Submit new draft; then Explicit error; existing entries intact.

## REM-001 | One-time reminders
**P0** | Build T12 | Validate T12 | Spec: 05-business-rules

As an owner, I want schedule an alert at a chosen time.

Acceptance criteria:
- **REM-001-A** (integration): Given Fake clock and active note; when Create future once reminder, advance clock, run scan twice; then One occurrence/notification, state completed.
- **REM-001-B** (integration): Given Past once or invalid zone; when Create structured schedule; then 422; no reminder.
- **REM-001-C** (integration): Given Paused once in past; when Resume; then 422 until edited; cancelled terminal.

## REM-002 | Recurring reminders
**P0** | Build T12 | Validate T12 | Spec: 05-business-rules

As an owner, I want schedule repeated daily, weekly and monthly alerts.

Acceptance criteria:
- **REM-002-A** (integration): Given Fake clock with DST gap and overlap; when Schedule 02:30 spring and 01:30 fall in America/New_York; then Gap shift +1h, earlier overlap instant.
- **REM-002-B** (integration): Given Monthly day 31; when Advance Jan through Mar; then Feb clamps; Mar 31 restored.
- **REM-002-C** (integration): Given Several missed dates and worker restart; when Run due scan; then Most recent within 24h fires once; older skipped; future next.
- **REM-002-D** (unit): Given Weekly interval 2, multiple weekdays; when Compute across week boundary; then Anchored ISO week, selected weekdays correct.

## REM-003 | Reminder command grammar
**P0** | Build T12 | Validate T12 | Spec: 05-business-rules

As an owner, I want set reminders with text instead of forms.

Acceptance criteria:
- **REM-003-A** (integration): Given Owner zone Denver and fake clock; when Capture relative, tomorrow, ISO date, every Monday; then Correct structured schedule and note.
- **REM-003-B** (e2e): Given Offline relative reminder; when Submit after reconnect; then Relative to server receipt; UI warns queued timing.
- **REM-003-C** (integration): Given PAT lacks reminders:write; when Capture explicit reminder command; then 403; no side effects.

## NOT-001 | In-app notifications and Web Push
**P1** | Build T12 | Validate T12 | Spec: 05-business-rules;07-ux

As an owner, I want receive and review reminders without paid services.

Acceptance criteria:
- **NOT-001-A** (integration): Given Push not configured; when Reminder fires; open notification and mark read; then In-app works, unread count updates.
- **NOT-001-B** (integration): Given Push fake returns 410 then transient failures; when Deliver events; then Disable expired subscription; retry transient; no duplicate in-app.
- **NOT-001-C** (manual): Given Actual Android with push enabled; when Grant permission, fire reminder, click; then Generic alert; opens authenticated note/notification.

## UI-001 | List inbox, filters and note detail
**P0** | Build T13 | Validate T13 | Spec: 07-ux;05-business-rules

As an owner, I want review and edit saved information efficiently.

Acceptance criteria:
- **UI-001-A** (e2e): Given Pinned and ordinary notes; when Open list, hide completed, search and navigate detail; then Correct order/filter; edit and conflict states.
- **UI-001-B** (e2e): Given Network unavailable or no data; when Open inbox; then Honest loading/error/empty state, capture remains available.

## UI-002 | Board view
**P1** | Build T13 | Validate T13 | Spec: 07-ux;05-business-rules

As an owner, I want organize notes visually by tags.

Acceptance criteria:
- **UI-002-A** (integration): Given Note with tags A and X, visible A/B; when Move A card to B; then A removed, B added, X preserved.
- **UI-002-B** (integration): Given Multi-tag note; when Move to untagged column; then All board-visible tags removed, unrelated preserved.
- **UI-002-C** (e2e): Given Keyboard-only user; when Move using menu; then Same result as drag.

## UI-003 | Flexible grid and ordering
**P1** | Build T13 | Validate T13 | Spec: 07-ux;05-business-rules

As an owner, I want rearrange a visual collection.

Acceptance criteria:
- **UI-003-A** (integration): Given Manual sort with 3 notes; when Move note between neighbors; then Order persists after reload.
- **UI-003-B** (e2e): Given Filtered grid or stale version; when Attempt move; then UI disables filtered reorder; stale rejected.

## UI-004 | Calendar view
**P1** | Build T13 | Validate T13 | Spec: 07-ux;05-business-rules

As an owner, I want see captures and reminders on dates.

Acceptance criteria:
- **UI-004-A** (integration): Given Owner zone with UTC boundary crossing; when Open month/day agenda; then Dates local; created vs due vs fired labeled.
- **UI-004-B** (integration): Given Query interval 93 days; when Request calendar; then 422; no unbounded query.

## UI-005 | Swipe review
**P1** | Build T13 | Validate T13 | Spec: 07-ux;05-business-rules

As an owner, I want process inbox one note at a time.

Acceptance criteria:
- **UI-005-A** (e2e): Given Pinned plus three unpinned active notes; when Open swipe, skip then archive then undo; then Oldest unpinned first, skip no write, archive/restore correct.

## UI-006 | Preferences and accessibility
**P1** | Build T13 | Validate T13 | Spec: 07-ux

As an owner, I want customize appearance and use app with keyboard.

Acceptance criteria:
- **UI-006-A** (integration): Given Owner updates dark theme, large text and timezone; when Reload on second browser; then Preferences persisted; reminders unchanged.
- **UI-006-B** (e2e): Given Core pages at 200% zoom and keyboard only; when Run axe and manual focus check; then No critical/serious accessibility findings; functions reachable.

## API-001 | Versioned REST and scoped PATs
**P0** | Build T14 | Validate T14 | Spec: 06-api-mcp;08-security

As an owner, I want automate my data from scripts or Tasker.

Acceptance criteria:
- **API-001-A** (integration): Given Cookie-auth owner; when Create read-only PAT, use, revoke; then Secret once; reads allowed, writes 403, revoked 401.
- **API-001-B** (contract): Given Published contract; when Run operation schema/status parity checks; then All paths, methods, scopes and schemas match implementation.
- **API-001-C** (integration): Given Rate limit exceeded; when Send excess requests; then 429 and Retry-After; no private body in logs.

## MCP-001 | OAuth MCP transport
**P0** | Build T15 | Validate T15 | Spec: 06-api-mcp;08-security

As an owner, I want authorize an external AI client without embedding AI.

Acceptance criteria:
- **MCP-001-A** (manual): Given Registered compatible client; when Discover metadata, PKCE login/consent, initialize, list tools; then Valid scoped token; stable tool inventory.
- **MCP-001-B** (contract): Given Wrong audience/redirect/PKCE or revoked token; when Attempt connection or refresh; then Denied; no tool execution.
- **MCP-001-C** (ops): Given Local private deployment; when Review client connection docs; then Reachability and unsupported clients explicitly documented.

## MCP-002 | MCP tool parity and safety
**P0** | Build T15 | Validate T15 | Spec: 06-api-mcp

As an owner, I want use external assistants to capture and retrieve my information.

Acceptance criteria:
- **MCP-002-A** (contract): Given Authorized SDK client; when Call capture, search, update, list, reminder tools; then Schema-valid results, identical business rules to REST.
- **MCP-002-B** (contract): Given Read-only scope and hostile note content; when Call write and read note; then Write denied; content treated as data; no purge/admin tools.
- **MCP-002-C** (contract): Given Stale expectedVersion and invalid arguments; when Call update tool; then Tool error, no mutation.

## INT-001 | Signed outbound webhooks
**P1** | Build T16 | Validate T16 | Spec: 05-business-rules;08-security

As an owner, I want integrate with external automation systems.

Acceptance criteria:
- **INT-001-A** (integration): Given Enabled test destination; when Capture note and inspect fake delivery; then Stable event ID, HMAC verifies, minimal payload.
- **INT-001-B** (integration): Given Transient then terminal failures; when Run retry worker with fake clock; then Correct delays, dead-letter status, manual retry if enabled.
- **INT-001-C** (integration): Given Private IP, DNS rebinding or redirect; when Create/deliver webhook; then Blocked, no private network request.

## DAT-001 | Portable export
**P1** | Build T17 | Validate T17 | Spec: 05-business-rules;09-deployment

As an owner, I want retain ownership of all personal records.

Acceptance criteria:
- **DAT-001-A** (integration): Given Notes/tags/items/files/reminders/rules; when Export with CSV and Markdown; then Manifest+hashes+canonical JSON+optional derivatives; no credentials.
- **DAT-001-B** (integration): Given Foreign job ID or expired job; when Download; then 404; expired file cleaned.

## DAT-002 | Import and migration
**P1** | Build T17 | Validate T17 | Spec: 05-business-rules

As an owner, I want move portable data to a fresh or existing installation.

Acceptance criteria:
- **DAT-002-A** (integration): Given Valid exported ZIP with file and collisions; when Import into fresh then existing owner; then IDs remapped, bytes preserved, tag reuse, lists renamed, rules disabled and reminders paused.
- **DAT-002-B** (integration): Given ZIP traversal, invalid hash, foreign reference or quota breach; when Import; then Failed job with safe code; zero partial domain writes.

## OPS-001 | Self-hosted deployment and configuration
**P0** | Build T18 | Validate T18 | Spec: 09-deployment

As an owner, I want run the application on my own infrastructure.

Acceptance criteria:
- **OPS-001-A** (ops): Given Clean host and secret files; when Provision owner, migrate, start Compose with TLS; then App reachable, DB/app ports private, no default password.
- **OPS-001-B** (ops): Given Misconfigured origin or read-only data root; when Start deployment; then Fail safely with diagnostic; no secrets logged.

## OPS-002 | Backup and restore
**P0** | Build T18 | Validate T18 | Spec: 09-deployment

As an owner, I want recover from failure without losing my records.

Acceptance criteria:
- **OPS-002-A** (ops): Given Seeded DB, attachments and encrypted integration config; when Backup, restore to isolated volumes; then Record counts/hash/key decryption correct; measured RPO/RTO.
- **OPS-002-B** (ops): Given Interrupted backup; when Fail copy then retry; then Maintenance lock released; prior backup intact.

## OPS-003 | Retention, jobs and monitoring
**P0** | Build T18 | Validate T18 | Spec: 03-architecture;09-deployment

As an owner, I want keep service reliable without manual cleanup.

Acceptance criteria:
- **OPS-003-A** (integration): Given Expired trash, transfer, idempotency and orphan staging; when Run cleanup twice; then Only eligible data removed; idempotent.
- **OPS-003-B** (integration): Given Worker killed during delivery or due scan; when Restart; then Lease recovered, occurrence unique, durable work not lost.
- **OPS-003-C** (ops): Given Low disk and failed jobs; when Run diagnostics; then Safe actionable metrics; no note bodies.

## QLT-001 | Performance, privacy and release gates
**P0** | Build T19 | Validate T19 | Spec: 01-product;10-testing;11-roadmap

As an owner, I want trust the complete application under realistic load.

Acceptance criteria:
- **QLT-001-A** (ops): Given 2vCPU/4GiB, seeded 10k/25k notes; when Measure 5 concurrent captures and search p95; then Capture <750ms server and <2s LAN UI; search <500ms server.
- **QLT-001-B** (ops): Given Release candidate; when Run full CI, manual Android/MCP, restore, security review; then Every required acceptance ID mapped to evidence; blockers reported.
- **QLT-001-C** (ops): Given Network monitoring with push/webhooks disabled; when Exercise core and MCP operations; then No AI, telemetry or external URL fetching.

## Deferred (not v1 commitments)
- Native Android companion, widgets, inbound SMS/WhatsApp/email, browser extension.
- AI inference, semantic search, OCR, transcription, embedded assistants.
- Rich-text editing, remote link previews, collaboration/public sharing, calendar synchronization, object storage adapter, native desktop, SaaS billing.
