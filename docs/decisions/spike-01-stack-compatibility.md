# Spike 1: .NET 10, EF Core 10, Npgsql 10, Hangfire.PostgreSql and PostgreSQL 17

Task: T01. Status: **PASS**. Evidence: `tests/CaptureHub.Tests.Integration/Spikes/StackCompatibilitySpikeTests.cs`
(7 tests against a real `postgres:17-bookworm` Testcontainers instance, green on 6 consecutive runs).

## Question

Do the pinned package versions (see `versions.md`) run together on PostgreSQL 17 and support every database
feature the spec depends on, without raw SQL beyond what `AGENTS.md` allows (parameterised full-text and locking)?

## Results

| Capability the spec relies on | Result |
|---|---|
| Server really is PostgreSQL 17 | `server_version_num` starts with 17 |
| Unique index that treats NULL parents as equal (`NULLS NOT DISTINCT`) | Works through `HasIndex(...).IsUnique().AreNullsDistinct(false)`; a duplicate raises SQLSTATE `23505` |
| Generated `tsvector` column, `simple` configuration, GIN index | Works through `HasGeneratedTsVectorColumn`; `EF.Functions.WebSearchToTsQuery("simple", ...)` supports phrases, `or` and negation |
| `smallint[]`, `jsonb`, `timestamptz` round trip | Exact round trip, UTC preserved |
| Work claiming by two workers | `FOR UPDATE SKIP LOCKED` hands out disjoint rows |
| Per-owner serialisation | `pg_advisory_xact_lock(hashtextextended(...))` serialises concurrent transactions |
| Hangfire with PostgreSQL storage | Job enqueued, executed and reaches `Succeeded`; storage lives in schema `hangfire` |

## Findings that changed the build

- `Hangfire.PostgreSql 1.21.1` marks the string-based `PostgreSqlStorage` constructor obsolete, which fails a
  warnings-as-errors build. Use the `NpgsqlConnectionFactory` overload.
- `Hangfire.Core` pulls `Newtonsoft.Json 11.0.1`, which has a high-severity advisory. Pinned centrally to 13.0.4
  (see `Directory.Packages.props`). The NuGet audit gate is set to fail on high severity.
- The Hangfire job state is eventually consistent with its side effect, so tests must poll for the state, not read it
  immediately after the side effect (this was a real flaky-test cause, fixed by polling).
- `SqlQueryRaw` needs a composable query: `SHOW server_version_num` does not work, use `SELECT current_setting(...)`.

## Decision

No change to the planned stack. Hangfire keeps its own `hangfire` schema, outside EF migrations.
