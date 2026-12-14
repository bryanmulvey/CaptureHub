using System.Net;
using System.Text.Json;
using CaptureHub.Host.Cli;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CaptureHub.Tests.Integration;

/// <summary>FND-001: reproducible foundation, readiness semantics, and safe failure.</summary>
[Collection(PostgresCollection.Name)]
public sealed class FoundationTests(PostgresFixture postgres)
{
    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FND_001_A_Ready_returns_200_when_database_is_migrated_and_storage_writable()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = factory.CreateClient();

        var live = await GetAsync(client, "/health/live");
        var ready = await GetAsync(client, "/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.Status);
        Assert.Equal(HttpStatusCode.OK, ready.Status);
        using var json = JsonDocument.Parse(ready.Body);
        Assert.Equal("ready", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("ok", json.RootElement.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("ok", json.RootElement.GetProperty("checks").GetProperty("storage").GetString());
    }

    [Fact]
    public async Task FND_001_A_Migrate_command_is_idempotent_and_makes_the_schema_compatible()
    {
        var connection = await postgres.CreateDatabaseAsync(); // empty, nothing applied
        var dataRoot = Path.Combine(Path.GetTempPath(), $"ch-cli-{Guid.NewGuid():N}");
        var overrides = new Dictionary<string, string?>
        {
            ["PUBLIC_ORIGIN"] = "http://localhost",
            ["DB_CONNECTION"] = connection,
            ["DATA_ROOT"] = dataRoot,
            ["ASPNETCORE_ENVIRONMENT"] = "Testing", // the same variable the container sets; no --environment argument
        };

        var first = await Cli.TryRunAsync(["migrate"], overrides);
        var second = await Cli.TryRunAsync(["migrate"], overrides);
        Assert.Equal(0, first);
        Assert.Equal(0, second);

        await using var db = PostgresFixture.NewContext(connection);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task FND_001_B_Unmigrated_database_is_not_ready()
    {
        await using var factory = new HostFactory(await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var ready = await GetAsync(client, "/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.Status);
        using var json = JsonDocument.Parse(ready.Body);
        Assert.Equal("fail", json.RootElement.GetProperty("checks").GetProperty("database").GetString());
    }

    [Fact]
    public async Task FND_001_B_Unreachable_database_returns_503_and_leaks_nothing()
    {
        var unreachable = "Host=127.0.0.1;Port=1;Database=capturehub;Username=leaky_user;Password=leaky_password;Timeout=2;Pooling=false";
        await using var factory = new HostFactory(unreachable);
        using var client = factory.CreateClient();

        var live = await GetAsync(client, "/health/live");
        var ready = await GetAsync(client, "/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.Status); // liveness never depends on the database
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.Status);
        foreach (var secret in new[] { "127.0.0.1", "leaky_user", "leaky_password", "capturehub", "Exception", "at Npgsql" })
        {
            Assert.DoesNotContain(secret, ready.Body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task FND_001_B_Database_newer_than_the_app_is_not_ready()
    {
        var connection = await postgres.CreateMigratedDatabaseAsync();
        await using (var raw = new NpgsqlConnection(connection))
        {
            await raw.OpenAsync();
            await using var command = raw.CreateCommand();
            command.CommandText = "INSERT INTO __ef_migrations_history (migration_id, product_version) VALUES ('29990101000000_FromTheFuture', '99.0.0')";
            await command.ExecuteNonQueryAsync();
        }

        await using var factory = new HostFactory(connection);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await GetAsync(client, "/health/ready")).Status);
    }

    [Fact]
    public async Task FND_001_B_Unwritable_storage_is_not_ready()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/health/ready")).Status);

        var blobs = Path.Combine(factory.DataRoot, "blobs");
        Directory.Delete(blobs);
        File.WriteAllText(blobs, "no longer a directory");

        var ready = await GetAsync(client, "/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.Status);
        using var json = JsonDocument.Parse(ready.Body);
        Assert.Equal("fail", json.RootElement.GetProperty("checks").GetProperty("storage").GetString());
        Assert.DoesNotContain(factory.DataRoot, ready.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_api_paths_return_a_json_problem_not_html()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/does-not-exist");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("not_found", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(response.Headers.GetValues("X-Request-Id").Single(), json.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task Responses_carry_security_headers_and_private_responses_are_not_cacheable()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("object-src 'none'", csp);
        Assert.Contains("base-uri 'none'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public async Task A_wrong_Host_header_is_rejected()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync(), publicOrigin: "https://capture.example.org");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/anything");
        request.Headers.Host = "evil.example.net";

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Request_ids_are_echoed_when_safe_and_replaced_when_hostile()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = factory.CreateClient();

        using var good = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        good.Headers.Add("X-Request-Id", "client-request-0001");
        Assert.Equal("client-request-0001", (await client.SendAsync(good)).Headers.GetValues("X-Request-Id").Single());

        using var bad = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        bad.Headers.TryAddWithoutValidation("X-Request-Id", "<script>x</script>");
        Assert.Matches("^[0-9a-f]{32}$", (await client.SendAsync(bad)).Headers.GetValues("X-Request-Id").Single());
    }

    [Fact]
    public async Task Request_logs_omit_query_strings_and_bodies()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = factory.CreateClient();

        await client.GetAsync("/api/v1/search?q=my-private-note-text-7731");
        using var post = new HttpRequestMessage(HttpMethod.Post, "/api/v1/notes") { Content = new StringContent("{\"body\":\"secret-body-9912\"}") };
        await client.SendAsync(post);

        var logs = string.Join('\n', factory.Logs.Lines);
        Assert.Contains("HTTP GET", logs); // our own request line exists...
        Assert.DoesNotContain("my-private-note-text-7731", logs); // ...and carries no personal data
        Assert.DoesNotContain("secret-body-9912", logs);
    }
}
