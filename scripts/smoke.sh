#!/usr/bin/env bash
# Container-level smoke test for FND-001-A/B (and reused by OPS-001 later).
# Usage: scripts/smoke.sh [compose-file]   (default: infra/compose.dev.yaml)
# Builds and starts the stack, checks readiness, simulates a database outage, checks recovery, hardening and leak-freedom.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

COMPOSE_FILE="${1:-infra/compose.dev.yaml}"
PROJECT="capturehub-smoke"
BASE="${SMOKE_BASE_URL:-http://localhost:5080}"
compose() { docker compose -f "$COMPOSE_FILE" -p "$PROJECT" "$@"; }
pass() { printf '  PASS  %s\n' "$1"; }
fail() { printf '  FAIL  %s\n' "$1" >&2; FAILED=1; }
FAILED=0

cleanup() { compose down -v --remove-orphans >/dev/null 2>&1 || true; }
trap cleanup EXIT

expect_status() { # name url expected
  local got; got="$(curl -s -o /tmp/smoke-body -w '%{http_code}' --max-time 10 "$2" || true)"
  if [[ "$got" == "$3" ]]; then pass "$1 -> $got"; else fail "$1 -> expected $3, got $got"; fi
}

echo "== Provisioning dev secrets and starting stack ($COMPOSE_FILE)"
scripts/dev-secrets.sh >/dev/null
scripts/build-image.sh capturehub-app:dev
compose up -d --wait --wait-timeout 420

echo "== FND-001-A: app and PostgreSQL start, readiness succeeds"
expect_status "GET /health/live" "$BASE/health/live" 200
expect_status "GET /health/ready" "$BASE/health/ready" 200
grep -q '"status":"ready"' /tmp/smoke-body && pass "ready body reports status=ready" || fail "ready body unexpected: $(cat /tmp/smoke-body)"

echo "== Container hardening"
APP_ID="$(compose ps -q app)"
[[ "$(docker inspect -f '{{.HostConfig.ReadonlyRootfs}}' "$APP_ID")" == "true" ]] && pass "root filesystem is read-only" || fail "root filesystem is writable"
user="$(docker inspect -f '{{.Config.User}}' "$APP_ID")"
[[ -n "$user" && "$user" != "0" && "$user" != "root" ]] && pass "runs as non-root user ($user)" || fail "runs as root"
hdrs="$(curl -sI --max-time 10 "$BASE/health/live")"
grep -qi '^x-content-type-options: nosniff' <<<"$hdrs" && pass "nosniff header present" || fail "nosniff header missing"
grep -qi '^content-security-policy:.*frame-ancestors' <<<"$hdrs" && pass "CSP header present" || fail "CSP header missing"
grep -qi '^server:' <<<"$hdrs" && fail "Server header is exposed" || pass "no Server header"
curl -s --max-time 10 "$BASE/api/v1/nothing-here" -o /tmp/smoke-body -w '%{http_code} %{content_type}\n' | grep -q '^404 application/problem+json' && pass "unknown API path is a JSON 404" || fail "unknown API path did not return a JSON 404"
curl -s --max-time 10 "$BASE/" | grep -q '<div id="root">' && pass "SPA shell is served at /" || fail "SPA shell not served"
curl -s --max-time 10 "$BASE/some/client/route" | grep -q '<div id="root">' && pass "client routes fall back to the SPA shell" || fail "client route fallback broken"

echo "== FND-001-B: database outage -> 503 with no sensitive detail; liveness unaffected; recovery"
compose stop db >/dev/null
sleep 2
expect_status "GET /health/ready (db stopped)" "$BASE/health/ready" 503
for leak in "Password" "Username" "capturehub" "Npgsql" "Exception" "db:5432" "Host="; do
  if grep -qi -- "$leak" /tmp/smoke-body; then fail "503 body leaks '$leak'"; fi
done
[[ $FAILED == 0 ]] && pass "503 body contains no connection details or exception text"
expect_status "GET /health/live (db stopped)" "$BASE/health/live" 200
compose start db >/dev/null
for _ in $(seq 1 40); do
  [[ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "$BASE/health/ready" || true)" == "200" ]] && break
  sleep 2
done
expect_status "GET /health/ready (db restarted)" "$BASE/health/ready" 200

echo "== No secrets in images or logs"
pw="$(cat infra/secrets/dev/db_password)"
if compose logs 2>&1 | grep -qF -- "$pw"; then fail "database password found in container logs"; else pass "database password absent from logs"; fi
if docker image inspect capturehub-app:dev | grep -qF -- "$pw"; then fail "database password found in image metadata"; else pass "database password absent from image metadata"; fi

if [[ $FAILED == 0 ]]; then echo "SMOKE OK"; else echo "SMOKE FAILED" >&2; exit 1; fi
