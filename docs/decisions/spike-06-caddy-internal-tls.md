# Spike 6: Caddy with its internal CA in front of the Compose stack

Task: T01. Status: **PASS** for Caddy 2.11.9 on the dev stack, verified by `scripts/proxy-check.sh` (all 19 checks).
**Not covered, stays BLOCKED:** trusting the exported CA on a real Android device and installing the PWA over it
(manual tests PWA-001-A and PWA-002-A), and public ACME certificates (needs a real domain and reachable ports 80 and 443).

Files: `infra/Caddyfile`, `infra/compose.proxy.yaml` (overlay on `compose.dev.yaml`), `scripts/proxy-check.sh`.
The production `compose.yaml` in T18 reuses the same Caddyfile and proxy service.

## Results

- HTTPS works with a certificate issued by the Caddy local CA, naming the configured host. Verification is real:
  without the exported root the same request fails certificate validation.
- The app, running as `Production` with `TRUSTED_PROXY` set to the compose subnet, sees the request as HTTPS: it emits
  HSTS through the proxy. Forwarded headers are honoured only from that network.
- Plain HTTP for the configured host redirects with 308 to HTTPS. App security headers pass through, and no `Server` header
  is sent.
- Only the proxy publishes ports (the overlay resets the dev database port). The app and database publish nothing.
- The proxy runs with a read-only root filesystem, all capabilities dropped except `NET_BIND_SERVICE`, and
  `no-new-privileges`.
- Wrong host names are refused: matching TLS name with a different `Host` header gets 421, an unconfigured TLS name gets
  no certificate, plain HTTP for an unknown host gets 421 with no server banner, and the app itself returns 400 for a
  foreign `Host`.

## Findings that changed the build

1. **Default Caddy answers a mismatched Host with an empty 200 and a `Server: Caddy` banner.** Fixed with
   `strict_sni_host on` and a catch-all `:80` block that returns 421. This was found by the check, not assumed.
2. **Caddy tries to install its root CA into the container's trust store and logs an error** (read-only filesystem).
   The spec forbids installing a CA without explicit owner action, so `skip_install_trust` is set. The owner exports
   the root with `docker compose cp proxy:/data/caddy/pki/authorities/local/root.crt .` and decides where to trust it.
3. **The sandbox's own HTTP(S) proxy intercepts curl even for local names.** The check passes `--noproxy "*"`; TLS
   verification is never disabled.
4. The listed Caddy port 443/udp is HTTP/3 and is harmless; the 2019 admin port is disabled (`admin off`).

## Left for T18

Production `compose.yaml` on ports 80 and 443, request body size limits that match the upload limits, rate limiting at
the proxy (the app still enforces its own), log format and retention, and the ACME variant for public names.
