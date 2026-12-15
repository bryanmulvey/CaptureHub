using System.Net;
using CaptureHub.Infrastructure.Jobs;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NodaTime;
using static CaptureHub.Tests.Integration.Notes.NoteWorld;

namespace CaptureHub.Tests.Integration.Notes;

/// <summary>T04: the Hangfire server really runs inside the host and the housekeeping job really removes expired trash.</summary>
[Collection(PostgresCollection.Name)]
public sealed class BackgroundJobsTests(PostgresFixture postgres)
{
    [Fact]
    public async Task The_recurring_maintenance_job_runs_in_the_host_and_purges_expired_trash_and_idempotency_keys()
    {
        await using var world = await NoteWorld.StartAsync(postgres, services => services.Configure<BackgroundJobsOptions>(o =>
        {
            o.Enabled = true;
            o.WorkerCount = 1;
            o.PollingInterval = TimeSpan.FromMilliseconds(200);
        }));

        var (expired, v1) = await world.NewNote("expired");
        var (kept, v2) = await world.NewNote("kept");
        await world.Action("trash", expired, Tag(v1));
        await world.Create("{\"body\":\"keyed\"}", key: "short-lived"); // leaves an idempotency record behind
        world.Harness.Clock.Advance(Duration.FromDays(29));
        await world.Action("trash", kept, Tag(v2)); // trashed 29 days after the other: still within retention when the first expires
        world.Harness.Clock.Advance(Duration.FromDays(2));

        // A separate client of the same Hangfire storage, as an operator tool would be: run the recurring job now.
        var storageOptions = new PostgreSqlStorageOptions { SchemaName = "hangfire" };
        var storage = new PostgreSqlStorage(new Hangfire.PostgreSql.Factories.NpgsqlConnectionFactory(world.Harness.Connection, storageOptions, _ => { }), storageOptions);
        var manager = new RecurringJobManager(storage);
        manager.Trigger(MaintenanceJobs.JobId);

        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline && await world.RowAsyncOrNull(expired) is not null)
        {
            await Task.Delay(200);
        }

        Assert.Null(await world.RowAsyncOrNull(expired));     // 31 days in the trash: gone
        Assert.NotNull(await world.RowAsyncOrNull(kept));     // trashed 2 days ago: still has its retention
        await using var db = world.Harness.Db();
        Assert.Equal(0, await db.IdempotencyRecords.IgnoreQueryFilters().CountAsync(r => r.Key == "short-lived")); // 31 days old: past the 7-day memory

        // Hangfire keeps its own tables in its own schema, separate from the application's (spec 04).
        await using var raw = new NpgsqlConnection(world.Harness.Connection);
        await raw.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM hangfire.set WHERE key = 'recurring-jobs' AND value = @id", raw);
        command.Parameters.AddWithValue("id", MaintenanceJobs.JobId);
        Assert.Equal(1L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task With_background_jobs_disabled_the_host_starts_without_touching_the_hangfire_schema()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await world.NewNote("just a note"); // forces the host to start

        await using var raw = new NpgsqlConnection(world.Harness.Connection);
        await raw.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'hangfire'", raw);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }
}
