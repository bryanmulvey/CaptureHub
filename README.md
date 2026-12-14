# Capture Hub | Implementation specification

> **Implementation status:** this repository now contains the specification *and* its in-progress implementation.
> Live status, evidence and blockers: [`planning/status.md`](planning/status.md). Build approach: [`BUILD_PLAN.md`](BUILD_PLAN.md).
> Developer setup: [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md).

**Version:** 1.0.0 | **Status:** approved baseline for implementation | **Date:** 2026-12-13

Capture Hub is a working name for a personal, self-hosted, web-first capture and organization system inspired by MindChuk. This repository is a specification, not a running application. It is designed to be copied into a new source repository and handed to an autonomous coding agent.

## Start here

1. Read `AGENTS.md` and `docs/01-product.md`.
2. Read `docs/02-requirements.md`, `docs/03-architecture.md`, `docs/04-data-model.md` and `docs/05-business-rules.md`.
3. Use `contracts/openapi.yaml` and `contracts/mcp-tools.json` as interface contracts; read `docs/06-api-mcp.md` before implementing either. Portable archive schemas are also included under `contracts/`.
4. Follow `docs/07-ux.md`, `docs/08-security.md`, `docs/09-deployment.md` and `docs/10-testing.md`.
5. Execute the dependency-ordered tasks in `planning/backlog.json` and follow the release gates in `docs/11-roadmap.md`. Use `planning/traceability.csv` to verify coverage. `planning/acceptance-tests.csv` contains the baseline acceptance cases.
6. Review the decisions and assumptions in `docs/decisions/` and consult `docs/12-references.md` for upstream technical references.

The canonical machine-readable feature catalog is `planning/features.json`. `docs/02-requirements.md` is a generated human-readable view. The detailed behavior in the other documents is normative. Contracts govern interface shapes, security governs authorization, and the data model governs persistence. If these conflict, stop the affected task, add a decision record, reconcile the relevant artifacts and tests; do not silently invent behavior. Do not let a code generator replace the specification.

## Non-negotiables

- Browser-based core, Android-first quick capture via installable PWA and share target.
- No embedded AI, embeddings, AI APIs, model inference or required paid services in v1.
- REST API and MCP are both first-class, with authenticated access and common business rules.
- Self-hostable, single-owner installation by default; every user-owned data access is owner-scoped.
- Offline capture is durable locally and explicitly queued; no claim of guaranteed background execution.
- Original content is preserved; automation is deterministic, predictable and reversible where feasible.
- Every in-scope feature must pass the defined acceptance tests before v1.0 is released.

## Kickoff prompt

Copy the following into your coding agent after placing these files in a fresh repository:

> Read AGENTS.md, README.md, the full docs directory, contracts, and planning files. Treat these specifications as the baseline. Implement the project in dependency order, starting with the foundation task. Record changes to decisions, requirements and contracts when justified. Run automated checks and update a tracked implementation-status file after each task. Do not claim unimplemented features or simulated tests are complete. Do not add AI, paid services, or unapproved scope. Use safe local defaults and never deploy to an external environment without authorization. If a requirement cannot be met, document the blocker, implement independent tasks, and propose a specific resolution. Continue through the release gates only when their evidence is present.

## Static validation

`python -m pip install PyYAML jsonschema` in an isolated development environment, then `python scripts/validate-spec.py`. The included `planning/spec-validation.txt` records the checks actually run on this package. This verifies local references, schema syntax, operation/feature coverage, test IDs and backlog ordering, not full OpenAPI conformance or a working application.

## Package status

All specifications are authored for a greenfield product. No application code, live service, tested Android build, infrastructure credentials, or external provider registration is supplied. Upstream library compatibility, browser behavior, OAuth interoperability, and performance require implementation-stage validation. This is a baseline, not a claim that every future implementation detail has been empirically verified.
