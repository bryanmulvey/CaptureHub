#!/usr/bin/env bash
# Runs the Playwright suite against the real host, a real PostgreSQL 17 container and owners created by the real CLI.
# Prerequisites: `dotnet build src/CaptureHub.Host`, `npm run build` in src/web, Docker, `npx playwright` browsers.
# Usage: tests/E2E/run.sh [playwright arguments...]
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
ROOT="$(cd ../.. && pwd)"
HOST_DLL="$ROOT/src/CaptureHub.Host/bin/Debug/net10.0/CaptureHub.Host.dll"
[[ -f "$HOST_DLL" ]] || { echo "Build the host first: dotnet build src/CaptureHub.Host" >&2; exit 2; }

NAME="capturehub-e2e-pg-$$"
cleanup() { docker rm -f "$NAME" >/dev/null 2>&1 || true; }
trap cleanup EXIT

DB_PASSWORD="$(head -c 18 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')"
docker run -d --name "$NAME" -e POSTGRES_PASSWORD="$DB_PASSWORD" -e POSTGRES_DB=capturehub -p 127.0.0.1::5432 postgres:17-bookworm >/dev/null
PORT="$(docker port "$NAME" 5432/tcp | head -1 | sed 's/.*://')"
for _ in $(seq 1 60); do
  docker exec "$NAME" pg_isready -U postgres -d capturehub >/dev/null 2>&1 && break
  sleep 1
done
docker exec "$NAME" pg_isready -U postgres -d capturehub >/dev/null || { echo "PostgreSQL did not become ready" >&2; exit 1; }
sleep 2 # the entrypoint restarts the server once after initialisation

export E2E_DB_CONNECTION="Host=127.0.0.1;Port=$PORT;Database=capturehub;Username=postgres;Password=$DB_PASSWORD"
export E2E_PORT="${E2E_PORT:-5081}"
export E2E_OWNER_PASSWORD="e2e passphrase $(head -c 12 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')"
export E2E_OWNER="e2e-owner"
export E2E_OWNER_2="e2e-owner-2"
export E2E_OWNER_3="e2e-owner-3" # a spec that needs a second owner must not depend on what another spec did to e2e-owner-2
mkdir -p .run/data

cli() { # verb username  (password on stdin)
  ASPNETCORE_ENVIRONMENT=Development PUBLIC_ORIGIN="http://localhost:$E2E_PORT" DATA_ROOT="$PWD/.run/data" DB_CONNECTION="$E2E_DB_CONNECTION" \
    dotnet "$HOST_DLL" "$@"
}
cli migrate
for owner in "$E2E_OWNER" "$E2E_OWNER_2" "$E2E_OWNER_3"; do
  printf '%s\n' "$E2E_OWNER_PASSWORD" | cli owner create "$owner"
done

npx playwright test --trace off "$@"
