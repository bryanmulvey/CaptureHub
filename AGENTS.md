# Agent operating instructions

## Mission and workflow

Implement Capture Hub exactly within the v1 scope. Read the canonical requirements, contracts, decisions and backlog before coding. Work one dependency-ready task at a time; keep `planning/status.md` updated with task ID, status, changed files, verification commands and actual results, open risks, and next task. Never mark a task complete solely because it compiles. Keep completed work functional across milestones. Commit logically scoped changes when a Git repository is available; never force-push or modify unrelated files.

## Architecture and implementation rules

- .NET 10 LTS / C#, ASP.NET Core, EF Core + Npgsql, PostgreSQL 17, React + TypeScript + Vite; PWA with explicit service worker; Hangfire with PostgreSQL persistence; OpenIddict for OAuth on ASP.NET Core Identity; official C# MCP SDK; Caddy reverse proxy; Docker Compose. Select stable compatible versions during T01 and lock them. Do not use preview dependencies without an ADR. No AI SDK or calls.
- Modular monolith, one database. API, MCP and worker call the same use cases; never duplicate domain behavior across transports. No direct DB queries from controllers or MCP handlers outside use-case/query services. Prefer simple DI, explicit transactions and typed DTOs. No generic repository wrapper around EF solely for abstraction. External adapters behind narrow interfaces, with deterministic fake adapters for tests.
- All user-controlled content and file names are untrusted. Always derive owner ID from authenticated identity; never from a request body. Scope lookups, nested resources, search, exports and jobs to owner. Deny by default, validate server-side, enforce constraints in DB where possible. Avoid raw SQL except parameterized full-text or locking queries. No secrets, payload bodies or note text in logs.
- Maintain migration scripts, API contract, MCP schema, tests and documentation together. Never destructively reset an existing DB to apply a migration. Use UTC instants and IANA zones; inject clocks. Handle retries and duplicates. Use async I/O, cancellation and bounded work.
- UI uses semantic HTML, keyboard support, responsive layout and proper status announcements. TypeScript strict, no blanket `any`, do not suppress compiler or lint errors as a workaround. No browser storage of bearer tokens. Do not fake offline durability.
- Use OpenAPI operation IDs and MCP names exactly. No breaking v1 contract changes without explicit versioning and ADR. Never expose internal exceptions or stack traces. Do not assume the caller is a trustworthy AI or browser.

## Verification

Run backend unit/integration tests against real PostgreSQL via Testcontainers, frontend lint/typecheck/unit tests, generated contract checks, Playwright browser flows, container build and Compose smoke tests as applicable. Add regression tests for every defect. For Android and external MCP interoperability, provide a reproducible manual checklist with observed results; label unavailable environments as blocked, not passed. Never weaken tests to pass. Verify migration from previous schema, rollback or forward-fix plan, data export/import round trip, and backup restoration before release.

## Definition of done

A feature is done when its acceptance cases pass, authorization and negative cases are implemented, relevant schema/contracts/docs are updated, error/recovery states are tested, no new unaddressed high/critical vulnerabilities exist, and status records cite real evidence. Each milestone must be runnable locally. A release must pass every required gate in the roadmap. If blocked by credentials, hardware, provider access or unsafe external action, continue with independent tasks and report the blocker; do not pretend verification occurred.
