using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Domain.Notes;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using static CaptureHub.Tests.Integration.Isolation.IsolationWorld;

namespace CaptureHub.Tests.Integration.Isolation;

/// <summary>T03 request pipeline: personal access tokens, scopes, owner from identity, preconditions, idempotency, audit.</summary>
[Collection(PostgresCollection.Name)]
public sealed class PipelineTests(PostgresFixture postgres)
{
    private static readonly string[] AllScopes = [.. Scopes.All];

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, path);

    private static HttpRequestMessage Post(string path, string json, string? ifMatch = null, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        return request;
    }

    // ---- personal access tokens -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_valid_token_reaches_its_owners_data_and_nobody_elses()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:read");

        var response = await client.SendAsync(Get($"{OperationCatalog.BasePath}/notes"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains(world.Alice.Marker, body, StringComparison.Ordinal);
        AssertNoLeak(body, world.Bob);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("unknown prefix")]
    [InlineData("wrong secret")]
    [InlineData("truncated")]
    [InlineData("not a token")]
    [InlineData("wrong scheme")]
    public async Task A_token_that_is_not_valid_is_401_with_a_bearer_challenge(string flaw)
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        var good = await world.Harness.MintTokenAsync(world.Alice.OwnerId, ["notes:read"], flaw == "expired" ? Duration.FromMinutes(5) : null, revoked: flaw == "revoked");
        if (flaw == "expired")
        {
            world.Harness.Clock.Advance(Duration.FromMinutes(6));
        }

        var presented = flaw switch
        {
            "unknown prefix" => "ch_" + "0".PadRight(8, '0') + good[11..],
            "wrong secret" => good[..^4] + (good[^4] == 'A' ? "BBBB" : "AAAA"),
            "truncated" => good[..^1],
            "not a token" => "hunter2",
            _ => good,
        };
        using var client = world.Harness.NewTokenClient(null);
        using var request = Get($"{OperationCatalog.BasePath}/notes");
        request.Headers.TryAddWithoutValidation("Authorization", flaw == "wrong scheme" ? "Basic " + presented : "Bearer " + presented);

        var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_token", flaw);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
        Assert.DoesNotContain(presented, await BodyAsync(response), StringComparison.Ordinal);
        Assert.Equal(0, world.Log.Count("listNotes"));
    }

    [Fact]
    public async Task A_token_in_the_request_means_the_cookie_is_ignored_in_both_directions()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        var bobToken = await world.Harness.MintTokenAsync(world.Bob.OwnerId, ["notes:read"]);

        // Alice's valid browser session plus Bob's valid token: the request is Bob's, entirely.
        using var withBobToken = Get($"{OperationCatalog.BasePath}/notes");
        withBobToken.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bobToken);
        var body = await BodyAsync(await world.AliceBrowser.Client.SendAsync(withBobToken));
        Assert.Contains(world.Bob.Marker, body, StringComparison.Ordinal);
        AssertNoLeak(body, world.Alice);

        // Alice's valid session plus a bad token: no fallback to the session.
        using var withBadToken = Get($"{OperationCatalog.BasePath}/notes");
        withBadToken.Headers.TryAddWithoutValidation("Authorization", "Bearer ch_deadbeef_" + new string('z', 43));
        await AssertProblemAsync(await world.AliceBrowser.Client.SendAsync(withBadToken), HttpStatusCode.Unauthorized, "invalid_token");
    }

    [Fact]
    public async Task A_token_is_not_a_session_and_a_session_cookie_is_not_a_token()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        var token = await world.Harness.MintTokenAsync(world.Alice.OwnerId, AllScopes);

        // The token as a cookie value authenticates nobody.
        using var asCookie = world.Harness.ReplayCookie("__Host-capturehub", token);
        await AssertProblemAsync(await asCookie.GetAsync($"{OperationCatalog.BasePath}/auth/session"), HttpStatusCode.Unauthorized, "unauthenticated");

        // Token-authenticated calls to session-only operations are refused even with every scope.
        using var client = world.Harness.NewTokenClient(token);
        await AssertProblemAsync(await client.SendAsync(Get($"{OperationCatalog.BasePath}/auth/session")), HttpStatusCode.Forbidden, "credential_not_allowed");
        await AssertProblemAsync(await client.SendAsync(Post($"{OperationCatalog.BasePath}/auth/password", "{\"currentPassword\":\"x\",\"newPassword\":\"y\"}")), HttpStatusCode.Forbidden, "credential_not_allowed");
    }

    [Fact]
    public async Task Last_used_is_recorded_at_most_every_five_minutes()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        var token = await world.Harness.MintTokenAsync(world.Alice.OwnerId, ["notes:read"]);
        using var client = world.Harness.NewTokenClient(token);
        async Task<Instant?> LastUsed()
        {
            await using var db = world.Harness.Db();
            return (await db.ApiTokens.IgnoreQueryFilters().SingleAsync()).LastUsedAt;
        }

        Assert.Null(await LastUsed());
        await client.SendAsync(Get($"{OperationCatalog.BasePath}/notes"));
        var first = await LastUsed();
        Assert.Equal(world.Harness.Clock.GetCurrentInstant(), first);

        world.Harness.Clock.Advance(Duration.FromMinutes(4));
        await client.SendAsync(Get($"{OperationCatalog.BasePath}/notes"));
        Assert.Equal(first, await LastUsed()); // a busy script does not turn every read into a write

        world.Harness.Clock.Advance(Duration.FromMinutes(2));
        await client.SendAsync(Get($"{OperationCatalog.BasePath}/notes"));
        Assert.Equal(world.Harness.Clock.GetCurrentInstant(), await LastUsed());
    }

    [Fact]
    public async Task A_token_without_the_write_scope_is_refused_before_anything_is_looked_up_and_state_is_unchanged()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var reader = await world.TokenForAsync(world.Alice, "notes:read", "tags:read", "tags:write");
        var path = $"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive";

        await AssertProblemAsync(await reader.SendAsync(Post(path, "{}", "\"1\"")), HttpStatusCode.Forbidden, "insufficient_scope");
        // The same refusal for a note that does not exist and for another owner's note: nothing about existence leaks.
        await AssertProblemAsync(await reader.SendAsync(Post($"{OperationCatalog.BasePath}/notes/{world.Bob.NoteId}/archive", "{}", "\"1\"")), HttpStatusCode.Forbidden, "insufficient_scope");
        await AssertProblemAsync(await reader.SendAsync(Post($"{OperationCatalog.BasePath}/notes/{Guid.NewGuid()}/archive", "{}", "\"1\"")), HttpStatusCode.Forbidden, "insufficient_scope");

        Assert.Equal(0, world.Log.Count("archiveNote"));
        await using var db = world.Harness.Db();
        var note = await db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == world.Alice.NoteId);
        Assert.Equal((NoteStatus.Active, 1L), (note.Status, note.Version));
    }

    [Fact]
    public async Task A_token_with_the_write_scope_needs_no_csrf_token_but_a_browser_session_does()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var writer = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive";

        // Scripts are not subject to CSRF (no ambient credential), but still to scope and preconditions.
        await AssertProblemAsync(await writer.SendAsync(Post(path, "{}")), HttpStatusCode.PreconditionRequired, "precondition_required");
        var ok = await writer.SendAsync(Post(path, "{}", "\"1\""));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var browserWithout = await world.AsAliceBrowserAsync(Post($"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive", "{}", "\"2\""), csrf: false);
        await AssertProblemAsync(browserWithout, HttpStatusCode.Forbidden, "csrf_invalid");
    }

    // ---- owner always comes from the identity ----------------------------------------------------------------------

    [Fact]
    public async Task The_owner_is_never_read_from_the_query_headers_or_body()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:read", "notes:write");
        var bob = world.Bob.OwnerId;

        using var listing = Get($"{OperationCatalog.BasePath}/notes?ownerId={bob}&owner_id={bob}");
        listing.Headers.TryAddWithoutValidation("X-Owner-Id", bob.ToString());
        var body = await BodyAsync(await client.SendAsync(listing));
        Assert.Contains(world.Alice.Marker, body, StringComparison.Ordinal);
        AssertNoLeak(body, world.Bob);

        // A body that names an owner is a malformed request (unknown field), and creates nothing for anyone.
        var smuggled = await client.SendAsync(Post($"{OperationCatalog.BasePath}/notes", $"{{\"body\":\"claimed\",\"ownerId\":\"{bob}\"}}"));
        await AssertProblemAsync(smuggled, HttpStatusCode.BadRequest, "invalid_request");

        // The owner in the query or a header is ignored: the note belongs to the authenticated owner.
        using var request = Post($"{OperationCatalog.BasePath}/notes?ownerId={bob}", "{\"body\":\"claimed\"}");
        request.Headers.TryAddWithoutValidation("X-Owner-Id", bob.ToString());
        var created = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var db = world.Harness.Db();
        Assert.Equal(world.Alice.OwnerId, (await db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == id)).OwnerId);
        Assert.Equal(0, await db.Notes.IgnoreQueryFilters().CountAsync(n => n.Body == "claimed" && n.OwnerId == bob));
    }

    [Fact]
    public async Task Handlers_that_forget_an_owner_predicate_still_see_only_their_owners_rows()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);

        // The forgetful probe and getPreferences have no owner predicate at all; the context's query filter is all that protects them.
        var own = await world.AsAliceBrowserAsync(Get($"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}"));
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        await AssertProblemAsync(await world.AsAliceBrowserAsync(Get($"{OperationCatalog.BasePath}/notes/{world.Bob.NoteId}")), HttpStatusCode.NotFound, "not_found");

        var everything = await BodyAsync(await world.AsAliceBrowserAsync(Get("/__probe/forgetful")));
        Assert.Contains(world.Alice.Marker, everything, StringComparison.Ordinal);
        AssertNoLeak(everything, world.Bob);

        var prefs = await world.AsAliceBrowserAsync(Get($"{OperationCatalog.BasePath}/preferences"));
        Assert.Equal(HttpStatusCode.OK, prefs.StatusCode); // exactly one row visible: SingleAsync would throw on two
    }

    // ---- preconditions ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task If_Match_gates_writes_missing_is_428_malformed_is_400_stale_is_412_and_a_match_bumps_the_version()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive";
        async Task<(string Status, long Version)> State()
        {
            await using var db = world.Harness.Db();
            var note = await db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == world.Alice.NoteId);
            return (note.Status, note.Version);
        }

        await AssertProblemAsync(await client.SendAsync(Post(path, "{}")), HttpStatusCode.PreconditionRequired, "precondition_required");
        await AssertProblemAsync(await client.SendAsync(Post(path, "{}", "1")), HttpStatusCode.BadRequest, "invalid_request");
        await AssertProblemAsync(await client.SendAsync(Post(path, "{}", "W/\"1\"")), HttpStatusCode.BadRequest, "invalid_request");
        var stale = await client.SendAsync(Post(path, "{}", "\"7\""));
        await AssertProblemAsync(stale, HttpStatusCode.PreconditionFailed, "precondition_failed");
        Assert.Equal("\"1\"", stale.Headers.ETag?.Tag); // the current tag, so the client can refetch deliberately
        Assert.Equal((NoteStatus.Active, 1L), await State());

        var ok = await client.SendAsync(Post(path, "{}", "\"1\""));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("\"2\"", ok.Headers.ETag?.Tag);
        Assert.Equal((NoteStatus.Archived, 2L), await State());

        await AssertProblemAsync(await client.SendAsync(Post(path, "{}", "\"1\"")), HttpStatusCode.PreconditionFailed, "precondition_failed"); // the old version is now stale
    }

    [Fact]
    public async Task A_nested_write_checks_the_parent_note_version_and_bumps_it()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/items/{world.Alice.ItemId}";

        using var stale = new HttpRequestMessage(HttpMethod.Delete, path);
        stale.Headers.TryAddWithoutValidation("If-Match", "\"9\"");
        await AssertProblemAsync(await client.SendAsync(stale), HttpStatusCode.PreconditionFailed, "precondition_failed");

        using var current = new HttpRequestMessage(HttpMethod.Delete, path);
        current.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var response = await client.SendAsync(current);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("\"2\"", response.Headers.ETag?.Tag); // the parent's version, as the contract says
    }

    // ---- idempotency -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_replayed_key_returns_the_original_response_even_though_its_If_Match_is_now_stale()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive";

        var first = await client.SendAsync(Post(path, "{}", "\"1\"", "key-1"));
        var replay = await client.SendAsync(Post(path, "{}", "\"1\"", "key-1")); // the version is 2 now, but the key is known
        var withoutKey = await client.SendAsync(Post(path, "{}", "\"1\""));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(await BodyAsync(first), await BodyAsync(replay));
        Assert.Equal(HttpStatusCode.PreconditionFailed, withoutKey.StatusCode);
        await using var db = world.Harness.Db();
        Assert.Equal(2, (await db.Notes.IgnoreQueryFilters().SingleAsync(n => n.Id == world.Alice.NoteId)).Version); // applied once
    }

    [Fact]
    public async Task A_key_is_scoped_to_its_owner_and_its_target()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var alice = await world.TokenForAsync(world.Alice, "notes:write");
        using var bob = await world.TokenForAsync(world.Bob, "notes:write");
        var created = $"{OperationCatalog.BasePath}/notes";

        var a = await alice.SendAsync(Post(created, "{\"title\":\"same\",\"body\":\"x\"}", idempotencyKey: "shared-key"));
        var b = await bob.SendAsync(Post(created, "{\"title\":\"same\",\"body\":\"x\"}", idempotencyKey: "shared-key"));
        Assert.Equal(HttpStatusCode.Created, a.StatusCode);
        Assert.Equal(HttpStatusCode.Created, b.StatusCode); // Bob's key is not Alice's, so nothing is replayed across owners
        Assert.NotEqual(await BodyAsync(a), await BodyAsync(b));

        // The same key against another target is a different request.
        var one = await alice.SendAsync(Post($"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive", "{}", "\"1\"", "target-key"));
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        var other = await alice.SendAsync(Post($"{created}/{Guid.NewGuid()}/archive", "{}", "\"1\"", "target-key"));
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task The_same_key_with_a_different_request_is_a_409_and_creates_nothing()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes";

        var first = await client.SendAsync(Post(path, "{\"title\":\"one\",\"body\":\"x\"}", idempotencyKey: "k"));
        var reordered = await client.SendAsync(Post(path, "{ \"body\": \"x\", \"title\": \"one\" }", idempotencyKey: "k")); // same request, different encoding
        var different = await client.SendAsync(Post(path, "{\"title\":\"two\",\"body\":\"x\"}", idempotencyKey: "k"));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(await BodyAsync(first), await BodyAsync(reordered));
        await AssertProblemAsync(different, HttpStatusCode.Conflict, "idempotency_key_reused");
        await using var db = world.Harness.Db();
        Assert.Equal(1, await db.Notes.IgnoreQueryFilters().CountAsync(n => n.OwnerId == world.Alice.OwnerId && (n.Title == "one" || n.Title == "two")));
    }

    [Fact]
    public async Task Concurrent_requests_with_one_key_create_exactly_one_note()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes";

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.SendAsync(Post(path, "{\"title\":\"racing\",\"body\":\"x\"}", idempotencyKey: "race"))));

        var bodies = new List<string>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            bodies.Add(await BodyAsync(response));
        }

        Assert.Single(bodies.Distinct());
        await using var db = world.Harness.Db();
        Assert.Equal(1, await db.Notes.IgnoreQueryFilters().CountAsync(n => n.Title == "racing"));
        Assert.Equal(1, await db.IdempotencyRecords.IgnoreQueryFilters().CountAsync(r => r.Key == "race"));
    }

    [Fact]
    public async Task A_key_is_remembered_for_seven_days_and_then_forgotten()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");
        var path = $"{OperationCatalog.BasePath}/notes";

        var first = await client.SendAsync(Post(path, "{\"title\":\"weekly\",\"body\":\"x\"}", idempotencyKey: "weekly"));
        world.Harness.Clock.Advance(Duration.FromDays(6) + Duration.FromHours(23));
        var stillKnown = await client.SendAsync(Post(path, "{\"title\":\"weekly\",\"body\":\"x\"}", idempotencyKey: "weekly"));
        world.Harness.Clock.Advance(Duration.FromHours(2));
        var forgotten = await client.SendAsync(Post(path, "{\"title\":\"weekly\",\"body\":\"x\"}", idempotencyKey: "weekly"));

        Assert.Equal(await BodyAsync(first), await BodyAsync(stillKnown));
        Assert.Equal(HttpStatusCode.Created, forgotten.StatusCode);
        Assert.NotEqual(await BodyAsync(first), await BodyAsync(forgotten));
    }

    [Fact]
    public async Task A_failed_mutation_stores_no_idempotency_record()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var client = await world.TokenForAsync(world.Alice, "notes:write");

        var refused = await client.SendAsync(Post($"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive", "{}", "\"9\"", "stale-key")); // 412
        Assert.Equal(HttpStatusCode.PreconditionFailed, refused.StatusCode);

        await using var db = world.Harness.Db();
        Assert.Equal(0, await db.IdempotencyRecords.IgnoreQueryFilters().CountAsync()); // errors are never replayed
        var retry = await client.SendAsync(Post($"{OperationCatalog.BasePath}/notes/{world.Alice.NoteId}/archive", "{}", "\"1\"", "stale-key"));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    // ---- audit trail, problem bodies, owner creation ---------------------------------------------------------------

    [Fact]
    public async Task Security_events_are_stored_with_the_request_id_and_never_with_credentials()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        const string wrongPassword = "definitely-not-the-password-1";
        using var browser = world.Harness.NewBrowser();

        var (failed, _) = await browser.LoginAsync("nobody-by-this-name", wrongPassword);
        var (bad, _) = await browser.LoginAsync("alice", wrongPassword);
        var (good, _) = await browser.LoginAsync("alice", Support.AuthHarness.StrongPassword);

        await using var db = world.Harness.Db();
        var events = await db.AuditEvents.IgnoreQueryFilters().OrderBy(e => e.CreatedAt).ThenBy(e => e.Action).ToListAsync();
        var unknown = events.Single(e => e.Action == "login_failed" && e.OwnerId is null);
        Assert.Equal(("anonymous", "failure"), (unknown.ActorKind, unknown.Outcome));
        Assert.Equal(failed.Headers.GetValues("X-Request-Id").Single(), unknown.CorrelationId);

        var wrong = events.Single(e => e.Action == "login_failed" && e.OwnerId == world.Alice.OwnerId);
        Assert.Equal(bad.Headers.GetValues("X-Request-Id").Single(), wrong.CorrelationId);
        var success = events.Single(e => e.Action == "login_succeeded" && e.OwnerId == world.Alice.OwnerId && e.CorrelationId == good.Headers.GetValues("X-Request-Id").Single());
        Assert.Equal(("owner", world.Alice.OwnerId), (success.ActorKind, success.ActorId));

        // The trail holds no credential: nothing in any column echoes what was submitted.
        var everything = JsonSerializer.Serialize(events.Select(e => new { e.Action, e.ActorKind, e.Outcome, e.TargetType, e.CorrelationId }));
        Assert.DoesNotContain("nobody-by-this-name", everything, StringComparison.Ordinal);
        Assert.DoesNotContain(wrongPassword, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(Support.AuthHarness.StrongPassword, everything, StringComparison.Ordinal);
        Assert.Contains(events, e => e.Action == "owner_created" && e.ActorKind == "operator" && e.OwnerId == world.Alice.OwnerId);
    }

    [Fact]
    public async Task Creating_an_owner_also_creates_their_default_preferences()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        await using var db = world.Harness.Db();

        var preferences = await db.Preferences.IgnoreQueryFilters().Where(p => p.OwnerId == world.Alice.OwnerId || p.OwnerId == world.Bob.OwnerId).ToListAsync();

        Assert.Equal(2, preferences.Count);
        Assert.All(preferences, p => Assert.Equal(("UTC", "system", "list", 1L), (p.Timezone, p.Theme, p.DefaultView, p.Version)));
    }

    [Fact]
    public async Task Unmounted_api_paths_and_wrong_methods_are_problem_json_for_everyone()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);
        using var anonymous = world.Anonymous();

        await AssertProblemAsync(await anonymous.GetAsync($"{OperationCatalog.BasePath}/no-such-operation"), HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(await world.AliceBrowser.GetAsync($"{OperationCatalog.BasePath}/no-such-operation"), HttpStatusCode.NotFound, "not_found");
        using var wrongMethod = new HttpRequestMessage(HttpMethod.Put, $"{OperationCatalog.BasePath}/auth/session");
        var refused = await world.AliceBrowser.Client.SendAsync(wrongMethod);
        await AssertProblemAsync(refused, HttpStatusCode.MethodNotAllowed, "method_not_allowed");
        Assert.Equal(["GET"], refused.Content.Headers.Allow);
    }

    [Fact]
    public async Task A_malformed_ID_in_the_path_is_400_for_the_signed_in_owner_but_scope_still_comes_first()
    {
        await using var world = await IsolationWorld.StartAsync(postgres);

        await AssertProblemAsync(await world.AsAliceBrowserAsync(Get($"{OperationCatalog.BasePath}/notes/not-a-uuid")), HttpStatusCode.BadRequest, "invalid_request");

        // A token that lacks the scope never gets as far as parsing the ID.
        using var wrongScope = await world.TokenForAsync(world.Alice, "tags:read");
        await AssertProblemAsync(await wrongScope.SendAsync(Get($"{OperationCatalog.BasePath}/notes/not-a-uuid")), HttpStatusCode.Forbidden, "insufficient_scope");
    }

    [Fact]
    public async Task Without_the_probe_module_only_implemented_operations_are_mounted()
    {
        await using var world = await IsolationWorld.StartAsync(postgres, probes: false);

        var registered = world.RegisteredOperations().Select(o => o.Operation.OperationId).ToArray();

        // Grows with each task: T02 auth, T04 notes, T05 tags, T06 capture. Anything else is not mounted yet.
        Assert.Equal(
            ["archiveNote", "capture", "changePassword", "createNote", "createTag", "deleteTag", "getCaptureResult", "getCsrf", "getNote", "getSession", "listNotes", "listTags", "login", "logout", "purgeNote", "restoreNote", "trashNote", "updateNote", "updateTag"],
            registered);
        await AssertProblemAsync(await world.AliceBrowser.GetAsync($"{OperationCatalog.BasePath}/preferences"), HttpStatusCode.NotFound, "not_found");
    }
}
