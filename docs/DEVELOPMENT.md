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
python scripts/check-traceability.py --through T03

# Full stack in containers, with a smoke test
scripts/smoke.sh
# or by hand
scripts/dev-secrets.sh && scripts/build-image.sh && docker compose -f infra/compose.dev.yaml up -d --wait
```

The dev stack listens on `http://localhost:5080` (loopback only) with a throwaway database; its secrets live in `infra/secrets/dev` (git-ignored).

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
