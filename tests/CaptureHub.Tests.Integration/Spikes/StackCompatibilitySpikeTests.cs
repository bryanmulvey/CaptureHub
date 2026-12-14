using System.Collections.Concurrent;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CaptureHub.Tests.Integration.Spikes;

/// <summary>
/// T01 spike 1: .NET 10 + EF Core 10 + Npgsql + Hangfire.PostgreSql + PostgreSQL 17.
/// Exercises exactly the database features the data model and architecture rely on, so a version problem
/// shows up now instead of in T05..T12. See docs/decisions/spike-01-stack-compatibility.md.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StackCompatibilitySpikeTests(PostgresFixture postgres)
{
    private sealed class Item
    {
        public Guid Id { get; set; }
        public Guid OwnerId { get; set; }
        public Guid? ParentId { get; set; }
        public string NormalizedName { get; set; } = "";
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public NpgsqlTypes.NpgsqlTsVector Search { get; set; } = null!;
        public short[] Weekdays { get; set; } = [];
        public DateTimeOffset DueAt { get; set; }
        public string Payload { get; set; } = "{}";
    }

    private sealed class SpikeDb(DbContextOptions<SpikeDb> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();

        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<Item>(e =>
            {
                e.ToTable("items");
                e.HasKey(x => x.Id);
                // Sibling-unique names where a NULL parent still collides (spec 04: NULLS NOT DISTINCT).
                e.HasIndex(x => new { x.OwnerId, x.ParentId, x.NormalizedName }).IsUnique().AreNullsDistinct(false);
                // Generated tsvector with the 'simple' config over several columns, GIN-indexed (spec 04/05).
                e.HasGeneratedTsVectorColumn(x => x.Search, "simple", x => new { x.Title, x.Body }).HasIndex(x => x.Search).HasMethod("GIN");
                e.Property(x => x.Weekdays).HasColumnType("smallint[]");
                e.Property(x => x.DueAt).HasColumnType("timestamp with time zone");
                e.Property(x => x.Payload).HasColumnType("jsonb");
            });
        }
    }

    private async Task<SpikeDb> NewDbAsync()
    {
        var options = new DbContextOptionsBuilder<SpikeDb>().UseNpgsql(await postgres.CreateDatabaseAsync()).UseSnakeCaseNamingConvention().Options;
        var db = new SpikeDb(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    [Fact]
    public async Task Server_is_PostgreSQL_17()
    {
        await using var db = await NewDbAsync();
        var version = await db.Database.SqlQueryRaw<string>("SELECT current_setting('server_version_num') AS \"Value\"").SingleAsync();
        Assert.StartsWith("17", version);
    }

    [Fact]
    public async Task Unique_index_treats_null_parents_as_equal()
    {
        await using var db = await NewDbAsync();
        var owner = Guid.NewGuid();
        db.Items.Add(new Item { Id = Guid.NewGuid(), OwnerId = owner, ParentId = null, NormalizedName = "home" });
        await db.SaveChangesAsync();
        db.Items.Add(new Item { Id = Guid.NewGuid(), OwnerId = owner, ParentId = null, NormalizedName = "home" });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", ((PostgresException)ex.InnerException!).SqlState); // unique_violation
    }

    [Fact]
    public async Task Generated_tsvector_supports_phrase_and_websearch_queries_with_the_simple_config()
    {
        await using var db = await NewDbAsync();
        var owner = Guid.NewGuid();
        db.Items.AddRange(
            new Item { Id = Guid.NewGuid(), OwnerId = owner, NormalizedName = "a", Title = "Router config", Body = "set the dhcp-range to 192.168.1.50 and enable ipv6" },
            new Item { Id = Guid.NewGuid(), OwnerId = owner, NormalizedName = "b", Title = "Groceries", Body = "milk, bread and config of the oven" });
        await db.SaveChangesAsync();

        var phrase = await db.Items.Where(i => i.Search.Matches(EF.Functions.WebSearchToTsQuery("simple", "\"router config\""))).Select(i => i.NormalizedName).ToListAsync();
        var either = await db.Items.Where(i => i.Search.Matches(EF.Functions.WebSearchToTsQuery("simple", "config -oven"))).Select(i => i.NormalizedName).ToListAsync();
        // Hostile input is only ever a bound parameter, never SQL.
        var hostile = await db.Items.Where(i => i.Search.Matches(EF.Functions.WebSearchToTsQuery("simple", "'; DROP TABLE items; --"))).CountAsync();

        Assert.Equal(["a"], phrase);
        Assert.Equal(["a"], either);
        Assert.Equal(0, hostile);
        Assert.Equal(2, await db.Items.CountAsync());
    }

    [Fact]
    public async Task Arrays_jsonb_and_timestamptz_round_trip_exactly()
    {
        await using var db = await NewDbAsync();
        var due = new DateTimeOffset(2027, 3, 14, 7, 30, 0, TimeSpan.Zero);
        var id = Guid.NewGuid();
        db.Items.Add(new Item { Id = id, OwnerId = Guid.NewGuid(), NormalizedName = "r", Weekdays = [1, 3, 7], DueAt = due, Payload = "{\"k\":[1,2,{\"z\":null}]}" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var loaded = await db.Items.SingleAsync(i => i.Id == id);
        Assert.Equal<short>([1, 3, 7], loaded.Weekdays);
        Assert.Equal(due, loaded.DueAt);
        Assert.Equal(TimeSpan.Zero, loaded.DueAt.Offset); // timestamptz always comes back as UTC
        Assert.Contains("\"z\": null", loaded.Payload); // jsonb normalizes whitespace but keeps content
    }

    [Fact]
    public async Task SkipLocked_lets_two_workers_claim_disjoint_rows()
    {
        await using var seed = await NewDbAsync();
        var connection = seed.Database.GetConnectionString()!;
        for (var i = 0; i < 4; i++)
        {
            seed.Items.Add(new Item { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid(), NormalizedName = $"job{i}" });
        }

        await seed.SaveChangesAsync();

        await using var a = new NpgsqlConnection(connection);
        await using var b = new NpgsqlConnection(connection);
        await a.OpenAsync();
        await b.OpenAsync();
        await using var txA = await a.BeginTransactionAsync();
        await using var txB = await b.BeginTransactionAsync();
        const string claim = "SELECT normalized_name FROM items ORDER BY normalized_name LIMIT 2 FOR UPDATE SKIP LOCKED";

        var first = await Claim(a, txA, claim);
        var second = await Claim(b, txB, claim); // while A still holds its locks
        Assert.Equal(2, first.Count);
        Assert.Equal(2, second.Count);
        Assert.Empty(first.Intersect(second));
    }

    private static async Task<List<string>> Claim(NpgsqlConnection c, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    [Fact]
    public async Task Advisory_transaction_locks_serialize_per_owner_work()
    {
        await using var db = await NewDbAsync();
        var connection = db.Database.GetConnectionString()!;
        await using var a = new NpgsqlConnection(connection);
        await using var b = new NpgsqlConnection(connection);
        await a.OpenAsync();
        await b.OpenAsync();
        await using var txA = await a.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('owner:42', 0))", a, txA))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        // A second session must not get the same owner lock while the first transaction is open.
        await using var tryLock = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended('owner:42', 0))", b);
        await using var txB = await b.BeginTransactionAsync();
        tryLock.Transaction = txB;
        Assert.False((bool)(await tryLock.ExecuteScalarAsync())!);

        await txA.CommitAsync();
        Assert.True((bool)(await tryLock.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Hangfire_PostgreSql_stores_and_runs_a_background_job_on_this_stack()
    {
        var connection = await postgres.CreateDatabaseAsync();
        var storageOptions = new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = true };
        var storage = new PostgreSqlStorage(new Hangfire.PostgreSql.Factories.NpgsqlConnectionFactory(connection, storageOptions, _ => { }), storageOptions);
        var marker = "spike-" + Guid.NewGuid().ToString("N");

        using var server = new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 1, SchedulePollingInterval = TimeSpan.FromMilliseconds(250) }, storage);
        IBackgroundJobClient client = new BackgroundJobClient(storage);
        var jobId = client.Enqueue(() => SpikeJobs.Record(marker));

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!SpikeJobs.Log.Contains(marker) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.Contains(marker, SpikeJobs.Log);

        // The job body running and Hangfire recording "Succeeded" are separate steps; wait for the state, don't race it.
        string? state = null;
        while (DateTime.UtcNow < deadline)
        {
            state = storage.GetMonitoringApi().JobDetails(jobId).History.FirstOrDefault()?.StateName;
            if (state == "Succeeded")
            {
                break;
            }

            await Task.Delay(100);
        }

        Assert.Equal("Succeeded", state);

        // Hangfire keeps its tables in its own schema, separate from the application's (spec 04).
        await using var raw = new NpgsqlConnection(connection);
        await raw.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'hangfire'", raw);
        Assert.True((long)(await cmd.ExecuteScalarAsync())! > 0);
    }
}

/// <summary>Hangfire serializes the method reference, so the job target must be a public static member of a public type.</summary>
public static class SpikeJobs
{
    public static readonly ConcurrentBag<string> Log = [];

    public static void Record(string marker) => Log.Add(marker);
}
