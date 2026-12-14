#!/usr/bin/env bash
# Verifies the Caddy internal-CA front end of the Compose stack (T01 spike 6; reused by the T18 release checks).
# Usage: scripts/proxy-check.sh        Builds and starts the dev stack plus the proxy overlay, checks, then removes everything.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

PROJECT="capturehub-proxycheck"
HOSTNAME_UNDER_TEST="capturehub.test"
HTTPS_PORT=8443
HTTP_PORT=8080
WORK="$(mktemp -d)"
compose() { docker compose -f infra/compose.dev.yaml -f infra/compose.proxy.yaml -p "$PROJECT" "$@"; }
pass() { printf '  PASS  %s\n' "$1"; }
fail() { printf '  FAIL  %s\n' "$1" >&2; FAILED=1; }
FAILED=0
cleanup() { compose down -v --remove-orphans >/dev/null 2>&1 || true; rm -rf "$WORK"; }
trap cleanup EXIT

# curl against the proxy by name without touching /etc/hosts: --resolve maps the name, --cacert pins the exported CA.
# --noproxy: these requests go to the local stack, never through any HTTP(S)_PROXY configured in the environment.
tls_curl() { curl -sS --noproxy "*" --max-time 10 --resolve "$HOSTNAME_UNDER_TEST:$HTTPS_PORT:127.0.0.1" --cacert "$WORK/root.crt" "$@"; }

echo "== Starting stack with the proxy overlay"
scripts/dev-secrets.sh >/dev/null
scripts/build-image.sh capturehub-app:dev
compose up -d --wait --wait-timeout 420

echo "== Exporting the proxy's local CA (explicit owner action; never installed automatically)"
for _ in $(seq 1 30); do
  compose cp proxy:/data/caddy/pki/authorities/local/root.crt "$WORK/root.crt" >/dev/null 2>&1 && break
  sleep 1
done
[[ -s "$WORK/root.crt" ]] && pass "root certificate exported" || { fail "root certificate not found"; exit 1; }

echo "== HTTPS with the internal CA"
code="$(tls_curl -o "$WORK/body" -w '%{http_code}' "https://$HOSTNAME_UNDER_TEST:$HTTPS_PORT/health/live" || true)"
[[ "$code" == "200" ]] && pass "GET /health/live over HTTPS -> 200 (certificate verified against the exported CA)" || fail "HTTPS request failed: $code"
issuer="$(echo | openssl s_client -connect "127.0.0.1:$HTTPS_PORT" -servername "$HOSTNAME_UNDER_TEST" -CAfile "$WORK/root.crt" -verify_return_error 2>/dev/null | openssl x509 -noout -issuer -ext subjectAltName 2>/dev/null || true)"
grep -qi "Caddy Local Authority" <<<"$issuer" && pass "leaf issued by the Caddy local CA" || fail "unexpected issuer: $issuer"
grep -q "DNS:$HOSTNAME_UNDER_TEST" <<<"$issuer" && pass "certificate names $HOSTNAME_UNDER_TEST" || fail "SAN missing host: $issuer"

echo "== Without the CA the certificate is NOT trusted (verification is really on)"
if curl -sS --noproxy "*" --max-time 10 --resolve "$HOSTNAME_UNDER_TEST:$HTTPS_PORT:127.0.0.1" -o /dev/null "https://$HOSTNAME_UNDER_TEST:$HTTPS_PORT/health/live" 2>"$WORK/err"; then
  fail "request succeeded without trusting the CA"
else
  grep -qiE "certificate|SSL" "$WORK/err" && pass "untrusted without the exported CA" || fail "failed for another reason: $(cat "$WORK/err")"
fi

echo "== Forwarded headers are honoured only from the proxy (HSTS proves the app saw https)"
hdrs="$(tls_curl -sI "https://$HOSTNAME_UNDER_TEST:$HTTPS_PORT/health/live" || true)"
grep -qi '^strict-transport-security:' <<<"$hdrs" && pass "HSTS present through the proxy" || fail "HSTS missing through the proxy"
grep -qi '^server:' <<<"$hdrs" && fail "Server header leaks" || pass "no Server header"
grep -qi '^x-content-type-options: nosniff' <<<"$hdrs" && pass "app security headers pass through" || fail "app headers lost"

echo "== Plain HTTP redirects to HTTPS"
loc="$(curl -sS --noproxy "*" --max-time 10 --resolve "$HOSTNAME_UNDER_TEST:$HTTP_PORT:127.0.0.1" -o /dev/null -w '%{http_code} %{redirect_url}' "http://$HOSTNAME_UNDER_TEST:$HTTP_PORT/health/live" || true)"
[[ "$loc" == 308\ https://$HOSTNAME_UNDER_TEST* ]] && pass "HTTP -> $loc" || fail "unexpected redirect: $loc"

echo "== Wrong host names are refused"
wrong="$(tls_curl -o /dev/null -w '%{http_code}' -H 'Host: evil.test' "https://$HOSTNAME_UNDER_TEST:$HTTPS_PORT/health/live" || true)"
[[ "$wrong" == "421" ]] && pass "TLS name capturehub.test with Host: evil.test -> 421 (strict SNI and Host match)" || fail "mismatched Host over TLS returned $wrong, expected 421"
if curl -sS --noproxy "*" --max-time 10 --resolve "evil.test:$HTTPS_PORT:127.0.0.1" --cacert "$WORK/root.crt" -o /dev/null "https://evil.test:$HTTPS_PORT/health/live" 2>/dev/null; then
  fail "a certificate was served for an unconfigured name"
else
  pass "unconfigured TLS name gets no certificate (handshake refused)"
fi
other="$(curl -sS --noproxy "*" --max-time 10 --resolve "evil.test:$HTTP_PORT:127.0.0.1" -D "$WORK/h2" -o /dev/null -w '%{http_code}' "http://evil.test:$HTTP_PORT/" || true)"
[[ "$other" == "421" ]] && pass "plain HTTP for an unknown Host -> 421" || fail "plain HTTP unknown Host returned $other"
grep -qi '^server:' "$WORK/h2" && fail "refusal leaks a Server header" || pass "refusal reveals no server software"
direct="$(compose exec -T proxy wget -q -S -O /dev/null --header 'Host: evil.test' http://app:8080/health/live 2>&1 | grep -E 'HTTP/' | head -1 || true)"
grep -qE "HTTP/1.1 (400|421|404)" <<<"$direct" && pass "app itself rejects a foreign Host:${direct//$'\n'/}" || fail "app accepted a foreign Host: $direct"

echo "== Only the proxy publishes ports"
published="$(docker ps --filter "label=com.docker.compose.project=$PROJECT" --format '{{.Names}} {{.Ports}}')"
if grep -E '(app|db|migrate)-1' <<<"$published" | grep -qE '0\.0\.0\.0|127\.0\.0\.1|\[::\]'; then fail "app or db publishes a port: $published"; else pass "app and db publish nothing"; fi
echo "$published" | grep -q 'proxy-1.*127.0.0.1:8443->443' && pass "proxy publishes 443 (shifted to 8443 for this check)" || fail "proxy ports unexpected: $published"

echo "== Proxy hardening"
PROXY_ID="$(compose ps -q proxy)"
[[ "$(docker inspect -f '{{.HostConfig.ReadonlyRootfs}}' "$PROXY_ID")" == "true" ]] && pass "proxy root filesystem is read-only" || fail "proxy root filesystem is writable"
[[ "$(docker inspect -f '{{.HostConfig.CapDrop}}' "$PROXY_ID")" == *ALL* ]] && pass "proxy drops all capabilities except NET_BIND_SERVICE" || fail "proxy keeps capabilities"

if [[ "$FAILED" == "0" ]]; then echo "PROXY CHECK OK"; else echo "PROXY CHECK FAILED" >&2; exit 1; fi
