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

echo "== SEC-001/SEC-002 plumbing in the real container: owner CLI, sign-in, deny-by-default"
OWNER_PW="smoke passphrase $(head -c 12 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')"
if printf '%s\n' "$OWNER_PW" | compose run --rm -T app owner create smoke-owner >/tmp/smoke-owner-out 2>&1; then pass "owner create (password on stdin) succeeded"; else fail "owner create failed: $(tail -3 /tmp/smoke-owner-out)"; fi
grep -qF -- "$OWNER_PW" /tmp/smoke-owner-out && fail "owner create printed the password" || pass "owner create did not print the password"
expect_status "GET /api/v1/auth/session without a session" "$BASE/api/v1/auth/session" 401
expect_status "GET /api/v1/notes is not mounted yet (JSON 404, never HTML)" "$BASE/api/v1/notes" 404
curl -s -o /tmp/smoke-body -w '%{http_code}' --max-time 10 -H 'Authorization: Bearer ch_deadbeef_xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx' "$BASE/api/v1/auth/session" | grep -q '^401$' && pass "an invalid bearer token is 401" || fail "an invalid bearer token was not 401"
JAR="$(mktemp)"
CSRF="$(curl -s --max-time 10 -c "$JAR" "$BASE/api/v1/auth/csrf" | python3 -I -c 'import json,sys;print(json.load(sys.stdin)["csrfToken"])')"
[[ -n "$CSRF" ]] && pass "anonymous CSRF token issued" || fail "no CSRF token issued"
login() { # password -> prints status; Set-Cookie headers to /tmp/smoke-headers
  curl -s -o /tmp/smoke-body -D /tmp/smoke-headers -w '%{http_code}' --max-time 15 -b "$JAR" -c "$JAR" -H "Origin: $BASE" -H "X-CSRF-Token: $CSRF" -H 'Content-Type: application/json' \
    --data "$(python3 -I -c 'import json,sys;print(json.dumps({"username":"smoke-owner","password":sys.argv[1]}))' "$1")" "$BASE/api/v1/auth/login"
}
[[ "$(login "not the password at all")" == "401" ]] && pass "wrong password -> 401" || fail "wrong password was not 401"
grep -q '"code":"invalid_credentials"' /tmp/smoke-body && pass "wrong password gives the generic invalid_credentials code" || fail "unexpected login error body: $(cat /tmp/smoke-body)"
[[ "$(login "$OWNER_PW")" == "200" ]] && pass "correct password signs in" || fail "sign-in failed: $(cat /tmp/smoke-body)"
cookie_line="$(grep -i '^set-cookie: __Host-capturehub=' /tmp/smoke-headers || true)"
grep -qi 'httponly' <<<"$cookie_line" && grep -qi 'secure' <<<"$cookie_line" && grep -qi 'samesite=lax' <<<"$cookie_line" && pass "session cookie is HttpOnly; Secure; SameSite=Lax" || fail "session cookie flags wrong: $cookie_line"
SESSION_COOKIE="$(sed -E 's/^[Ss]et-[Cc]ookie: (__Host-capturehub=[^;]*);.*/\1/' <<<"$cookie_line" | tr -d '\r')"
[[ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 -H "Cookie: $SESSION_COOKIE" "$BASE/api/v1/auth/session")" == "200" ]] && pass "the session cookie authenticates GET /api/v1/auth/session" || fail "session cookie was not accepted"
[[ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 -X POST -H "Origin: $BASE" -H "Cookie: $SESSION_COOKIE" "$BASE/api/v1/auth/logout")" == "403" ]] && pass "logout without the CSRF header is refused (403)" || fail "logout without CSRF was not refused"
rm -f "$JAR"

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
if compose logs 2>&1 | grep -qF -- "$OWNER_PW"; then fail "owner password found in container logs"; else pass "owner password absent from logs"; fi
if docker image inspect capturehub-app:dev | grep -qF -- "$pw"; then fail "database password found in image metadata"; else pass "database password absent from image metadata"; fi

if [[ $FAILED == 0 ]]; then echo "SMOKE OK"; else echo "SMOKE FAILED" >&2; exit 1; fi
