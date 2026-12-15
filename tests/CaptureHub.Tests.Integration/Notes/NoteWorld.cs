using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Domain.Notes;
using CaptureHub.Tests.Integration.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Notes;

/// <summary>
/// Two owners and the ways each can call the note API: a script with a personal access token, and a browser session with a
/// CSRF token. Purging a note is cookie-only by contract, so tests that purge use the browser.
/// </summary>
public sealed class NoteWorld : IAsyncDisposable
{
    public const string Base = OperationCatalog.BasePath;

    private NoteWorld(AuthHarness harness, Guid alice, Guid bob, HttpClient script, Browser browser, string csrf)
    {
        Harness = harness;
        Alice = alice;
        Bob = bob;
        Script = script;
        AliceBrowser = browser;
        Csrf = csrf;
    }

    public AuthHarness Harness { get; }

    public Guid Alice { get; }

    public Guid Bob { get; }

    /// <summary>Alice with a token holding every note scope (but, being a token, never able to purge).</summary>
    public HttpClient Script { get; }

    public Browser AliceBrowser { get; }

    public string Csrf { get; }

    public static async Task<NoteWorld> StartAsync(PostgresFixture postgres, Action<IServiceCollection>? configure = null)
    {
        var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000, configure);
        var alice = await harness.CreateOwnerAsync("alice");
        var bob = await harness.CreateOwnerAsync("bob");
        var script = harness.NewTokenClient(await harness.MintTokenAsync(alice, ["notes:read", "notes:write", "notes:delete"]));
        var browser = harness.NewBrowser();
        var (_, session) = await browser.LoginAsync("alice", StrongPassword);
        return new NoteWorld(harness, alice, bob, script, browser, session!.CsrfToken);
    }

    public HttpClient TokenFor(Guid owner, params string[] scopes) =>
        Harness.NewTokenClient(Harness.MintTokenAsync(owner, scopes).GetAwaiter().GetResult());

    // ---- requests ---------------------------------------------------------------------------------------------------

    public static HttpRequestMessage Json(HttpMethod method, string path, string? json, string? ifMatch = null, string? key = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        return request;
    }

    public Task<HttpResponseMessage> Create(string json, string? key = null, HttpClient? client = null) =>
        (client ?? Script).SendAsync(Json(HttpMethod.Post, $"{Base}/notes", json, key: key));

    public Task<HttpResponseMessage> Get(Guid id, HttpClient? client = null) =>
        (client ?? Script).SendAsync(Json(HttpMethod.Get, $"{Base}/notes/{id}", null));

    public Task<HttpResponseMessage> Patch(Guid id, string json, string? ifMatch, string? key = null, HttpClient? client = null) =>
        (client ?? Script).SendAsync(Json(HttpMethod.Patch, $"{Base}/notes/{id}", json, ifMatch, key));

    public Task<HttpResponseMessage> Action(string verb, Guid id, string? ifMatch, string? key = null, HttpClient? client = null) =>
        (client ?? Script).SendAsync(Json(HttpMethod.Post, $"{Base}/notes/{id}/{verb}", null, ifMatch, key));

    /// <summary>The purge, as the signed-in browser sends it (cookie, CSRF token, matching origin).</summary>
    public Task<HttpResponseMessage> PurgeAsBrowser(Guid id, string? ifMatch)
    {
        var request = Json(HttpMethod.Delete, $"{Base}/notes/{id}", null, ifMatch);
        request.Headers.Add("X-CSRF-Token", Csrf);
        request.Headers.Add("Origin", Origin);
        return AliceBrowser.Client.SendAsync(request);
    }

    // ---- results ----------------------------------------------------------------------------------------------------

    public static async Task<JsonElement> JsonOf(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>Creates a note as Alice (a script) and returns its ID and version.</summary>
    public async Task<(Guid Id, long Version)> NewNote(string body = "a note", string? title = null, bool pinned = false)
    {
        var payload = JsonSerializer.Serialize(new { body, title, pinned });
        var response = await Create(payload);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonOf(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("version").GetInt64());
    }

    public static string Etag(HttpResponseMessage response) => response.Headers.ETag?.Tag ?? throw new Xunit.Sdk.XunitException("The response has no ETag.");

    public static string Tag(long version) => $"\"{version}\"";

    public async Task<Note> RowAsync(Guid id)
    {
        await using var db = Harness.Db();
        return await db.Notes.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == id);
    }

    public async Task<Note?> RowAsyncOrNull(Guid id)
    {
        await using var db = Harness.Db();
        return await db.Notes.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(n => n.Id == id);
    }

    public async Task<Guid> SeedTagAsync(Guid owner, string name)
    {
        await using var db = Harness.Db();
        var tag = new Tag
        {
            Id = Guid.NewGuid(),
            OwnerId = owner,
            Name = name,
            NormalizedName = name.ToLowerInvariant(),
            CreatedAt = Harness.Clock.GetCurrentInstant(),
            UpdatedAt = Harness.Clock.GetCurrentInstant(),
        };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        return tag.Id;
    }

    public async ValueTask DisposeAsync()
    {
        Script.Dispose();
        AliceBrowser.Dispose();
        await Harness.DisposeAsync();
    }
}
