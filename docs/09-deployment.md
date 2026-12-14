# 09 | Deployment, operations and recovery

## Deployment baseline

Target Linux amd64 Docker Engine + Compose v2 on 2 vCPU/4 GiB RAM, 20 GiB free plus attachments/backups. ARM64 support desirable but not a gate. Services: `proxy` Caddy (ports 80/443 only), `app` ASP.NET host + embedded Hangfire/worker, `db` PostgreSQL 17; no DB or app port published in production. Private network, nonroot app UID, read-only root FS where possible, writable `/data/blobs`, `/data/staging`, `/data/transfers`, `/data/keys`, tmpfs `/tmp`; named DB volume; Caddy cert/config data persistent. App image multi-stage Node build then dotnet publish, final runtime image no SDK. Pin stable versions/digests in implementation. Health checks, restart unless-stopped, graceful shutdown 30s, migrations only via explicit one-shot `migrate` command before app startup, readiness fails if incompatible. Dev uses localhost HTTP, separate dev secrets and database; never expose dev auth. Local TLS via Caddy internal CA installed on Android/desktop or trusted public certificate using DNS/domain under owner control. Do not install a CA without explicit owner action. Private VPN/LAN default, no port forwarding. For external MCP clients, operator may explicitly configure reachable HTTPS origin and firewall; do not assume cloud clients can access LAN.

## Configuration contract

| Setting | Default / validation |
|---|---|
| `PUBLIC_ORIGIN` | Required https origin, no path, canonical Host and OAuth issuer; localhost http dev only. |
| `DB_CONNECTION_FILE` | Required secret file; separate migration role if possible; runtime role cannot create roles. |
| `DATA_ROOT` | `/data`; writable private dirs; fail startup if inaccessible. |
| `ASPNETCORE_ENVIRONMENT` | Production; dev overrides only explicitly. |
| `VAPID_SUBJECT` | Optional mailto/HTTPS contact; generate VAPID keys via CLI and store private key in key volume. Push disabled until configured. |
| `OWNER_QUOTA_BYTES` | 10737418240, positive, owner-level. |
| `MAX_UPLOAD_BYTES` | 26214400, upper bound 25 MiB in v1. |
| `TRASH_RETENTION_DAYS` | 30, 1..365. |
| `TZ` | UTC process; per-owner IANA preference. |
| `LOG_LEVEL` | Information; never log request bodies. |
| `WEBHOOKS_ENABLED` | true; public HTTPS-only policy. |
| `TRUSTED_PROXY` | Internal Caddy IP/network only. |
| `BACKUP_RECIPIENT` | Optional age public recipient; required for encrypted off-host backup. |

Provide `.env.example` with no credentials, `compose.yaml`, `compose.dev.yaml`, `Caddyfile`, `scripts/backup.sh`, `scripts/restore.sh`, `scripts/smoke.sh`, `scripts/init-owner.sh`, README instructions. Compose uses secrets files for DB passwords; bootstrap admin via interactive CLI `owner create`, `owner reset-password`; `oauth client add` with exact redirect URIs/scopes; `vapid generate`; `migrate`; `maintenance on/off`; `doctor` checks DB, storage, OAuth origin, push state, migration and disk. CLI commands run using `docker compose run --rm app ...` with input via stdin, no password command-line argument. Document initial provisioning, trusted cert, PWA install/share flow, API PAT generation, MCP client registration/connection, and troubleshooting. No default password.

## Backup and restore

Target RPO 24h, RTO 2h for <=10 GiB on target host; measure rehearsal. Daily operator-scheduled backup (cron/systemd timer optional provided example); retain 7 daily + 4 weekly encrypted off-host copies; never silently overwrite sole backup. Backup obtains exclusive maintenance lock, blocks mutations and workers, waits in-flight writes, `pg_dump -Fc`, copies blob files, key ring (needed for secrets), deployment config minus plaintext secrets or encrypt entire archive, SHA256 manifest, then releases lock even on failure. Do not include transient staging/exports; capture queue on client excluded. Restore into empty isolated volume with compatible app version, verify archive checksums, restore DB and blob/key paths, run migrations if necessary, verify counts and attachment hashes; reset/revoke external sessions/tokens if restoring after suspected compromise. Preserve DB schedules; outage catchup policy applies after start. Never restore over live volumes without explicit confirmation. Test actual round trip with attachment, reminder and encrypted integration configuration. Backups contain personal data; chmod 0600 and encrypt before off-host transfer.

## Operations

Expose health and local diagnostics with no sensitive fields. Alert via operator logs/monitor on disk free <15%, pending outbox oldest >5min, dead deliveries >0, due scan lag >90s, DB unavailable, backup older than 24h. User-visible integration status and notification permission. No telemetry outside host. Upgrade: read changelog, backup, pull pinned images, run migration, start, smoke and verify; if migration incompatible, restore backup to separate volumes, not downgrade schema blindly. Rollback UI/app only if schema backwards compatible. Security patch monthly or critical expedited; dependency and image scans in CI. Rotate PATs, OAuth clients, VAPID key (requires re-subscribe), DB secrets; document key ring rotation preserving old keys until data reprotected. Data retention jobs purge trash, expired jobs/idempotency/audit and orphan blobs; expose counts, safe errors.
