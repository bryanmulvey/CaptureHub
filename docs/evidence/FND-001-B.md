# FND-001-B: readiness when the database is absent or incompatible

Result: PASS

- **Date:** 2026-12-14
- **Scenario:** database absent or incompatible, request readiness, expect 503 with no sensitive information.

## Container level (`scripts/smoke.sh`)

```
PASS  GET /health/ready (db stopped) -> 503
PASS  503 body contains no connection details or exception text
PASS  GET /health/live (db stopped) -> 200      (liveness never depends on the database)
PASS  GET /health/ready (db restarted) -> 200   (recovers without restarting the app)
```

The 503 body was checked for: `Password`, `Username`, `capturehub`, `Npgsql`, `Exception`, `db:5432`, `Host=`. None present.

## Integration level (real PostgreSQL 17 via Testcontainers, `FoundationTests`)

- `FND_001_B_Unmigrated_database_is_not_ready`: empty database, 503, `database: fail`.
- `FND_001_B_Unreachable_database_returns_503_and_leaks_nothing`: unreachable host with credentials in the connection string; 503, and neither host, user, password nor database name appear in the body.
- `FND_001_B_Database_newer_than_the_app_is_not_ready`: unknown applied migration in history, 503.
- `FND_001_B_Unwritable_storage_is_not_ready`: storage check fails, 503, the data-root path is not leaked.

Result of `dotnet test tests/CaptureHub.Tests.Integration`: 11 passed, 0 failed.
