using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using CaptureHub.Domain.Notes;
using CaptureHub.Domain.Security;
using CaptureHub.Tests.Integration.Notes;
using Microsoft.EntityFrameworkCore;
using static CaptureHub.Tests.Integration.Notes.NoteWorld;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Capture;

/// <summary>
/// T06: universal capture (CAP-001) and the deterministic hashtag and command parser (CAP-002), through the real HTTP pipeline
/// and PostgreSQL. CAP-002 is validated at T12, when the reminder branch of the grammar exists; its tag and pin cases are
/// testable now. CAP-002-C (reminder-like text) is not.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CaptureTests(PostgresFixture postgres)
{
    /// <summary>A script token that may also read and write tags. <c>world.Script</c> has notes scopes only, which is what the scope tests use.</summary>
    private static HttpClient Full(NoteWorld world) => world.TokenFor(world.Alice, "notes:read", "notes:write", "notes:delete", "tags:read", "tags:write");

    private static string CapturePath => $"{Base}/capture";

    private static string ResultPath(Guid mutationId) => $"{CapturePath}/{mutationId}";

    private static Task<HttpResponseMessage> Capture(HttpClient client, object body) =>
        client.SendAsync(Json(HttpMethod.Post, CapturePath, JsonSerializer.Serialize(body)));

    private static Task<HttpResponseMessage> GetResult(HttpClient client, Guid mutationId) =>
        client.SendAsync(Json(HttpMethod.Get, ResultPath(mutationId), null));

    /// <summary>Alice's browser: the session cookie, the CSRF token and a matching Origin, as the web app sends them.</summary>
    private static Task<HttpResponseMessage> CaptureAsBrowser(NoteWorld world, object body, bool csrf = true)
    {
        var request = Json(HttpMethod.Post, CapturePath, JsonSerializer.Serialize(body));
        if (csrf)
        {
            request.Headers.Add("X-CSRF-Token", world.Csrf);
        }

        request.Headers.Add("Origin", Origin);
        return world.AliceBrowser.Client.SendAsync(request);
    }

    private static async Task<JsonElement> Created(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonOf(response);
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await JsonOf(response);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    private static async Task<JsonElement> NoteJson(NoteWorld world, Guid id)
    {
        var response = await world.Get(id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    private static async Task<List<Note>> NotesOf(NoteWorld world, Guid owner)
    {
        await using var db = world.Harness.Db();
        return await db.Notes.IgnoreQueryFilters().AsNoTracking().Where(n => n.OwnerId == owner).ToListAsync();
    }

    private static async Task<int> LedgerCount(NoteWorld world, Guid owner)
    {
        await using var db = world.Harness.Db();
        return await db.CaptureLedger.IgnoreQueryFilters().CountAsync(e => e.OwnerId == owner);
    }

    private static async Task<List<Tag>> TagsOf(NoteWorld world, Guid owner)
    {
        await using var db = world.Harness.Db();
        return await db.Tags.IgnoreQueryFilters().AsNoTracking().Where(t => t.OwnerId == owner).OrderBy(t => t.SortOrder).ThenBy(t => t.Name).ToListAsync();
    }

    private static async Task<List<NoteTag>> AssignmentsOf(NoteWorld world, Guid noteId)
    {
        await using var db = world.Harness.Db();
        return await db.NoteTags.IgnoreQueryFilters().AsNoTracking().Where(nt => nt.NoteId == noteId).ToListAsync();
    }

    private static string[] WarningCodes(JsonElement result) => [.. result.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()!)];

    // ------------------------------------------------------------------ CAP-001

    [Fact]
    public async Task CAP_001_A_text_and_a_url_make_one_active_note_with_the_original_text_and_the_url_is_never_fetched()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var listener = new TcpListener(IPAddress.Loopback, 0); // a server that would see any request made for the URL
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var url = $"http://127.0.0.1:{port}/article?id=7#part";
        var mutationId = Guid.NewGuid();

        var response = await Capture(world.Script, new { clientMutationId = mutationId, text = "Read this later", url });

        var result = await Created(response);
        var noteId = result.GetProperty("noteId").GetGuid();
        Assert.Equal(JsonValueKind.Null, result.GetProperty("itemId").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("reminderId").ValueKind);
        Assert.Equal(1, result.GetProperty("version").GetInt64());
        Assert.Equal("note", result.GetProperty("outcome").GetString());
        Assert.Empty(result.GetProperty("appliedRuleIds").EnumerateArray());
        Assert.Empty(result.GetProperty("warnings").EnumerateArray());
        Assert.Equal($"{Base}/notes/{noteId}", response.Headers.Location?.OriginalString);
        Assert.Equal("\"1\"", Etag(response));

        var note = await NoteJson(world, noteId);
        Assert.Equal("Read this later\n\n" + url, note.GetProperty("body").GetString());
        Assert.Equal("Read this later", note.GetProperty("originalText").GetString()); // exactly what was submitted
        Assert.Equal("active", note.GetProperty("status").GetString());
        Assert.Equal("note", note.GetProperty("type").GetString());
        Assert.Equal("api", note.GetProperty("source").GetString()); // a personal access token is a script
        Assert.Empty(note.GetProperty("tags").EnumerateArray());
        Assert.Single(await NotesOf(world, world.Alice));

        await Task.Delay(TimeSpan.FromMilliseconds(500)); // a fetch would arrive within the request or just after it
        Assert.False(listener.Pending(), "The server connected to the captured URL.");
    }

    [Fact]
    public async Task CAP_001_A_a_url_alone_or_a_title_alone_is_a_valid_capture_and_a_url_already_in_the_text_is_not_added_twice()
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var urlOnly = await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), url = "https://example.com/a" }));
        var urlNote = await NoteJson(world, urlOnly.GetProperty("noteId").GetGuid());
        Assert.Equal("https://example.com/a", urlNote.GetProperty("body").GetString());
        Assert.Equal(JsonValueKind.Null, urlNote.GetProperty("originalText").ValueKind); // no text was submitted

        var titleOnly = await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), title = "  Just a title  " }));
        var titled = await NoteJson(world, titleOnly.GetProperty("noteId").GetGuid());
        Assert.Equal("Just a title", titled.GetProperty("title").GetString());
        Assert.Equal(string.Empty, titled.GetProperty("body").GetString());

        var contained = await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = "see https://example.com/b now", url = "https://example.com/b" }));
        var containedNote = await NoteJson(world, contained.GetProperty("noteId").GetGuid());
        Assert.Equal("see https://example.com/b now", containedNote.GetProperty("body").GetString());
    }

    [Fact]
    public async Task CAP_001_A_a_browser_capture_is_from_the_web_and_needs_the_csrf_token()
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var created = await Created(await CaptureAsBrowser(world, new { clientMutationId = Guid.NewGuid(), text = "from the browser" }));
        Assert.Equal("web", (await NoteJson(world, created.GetProperty("noteId").GetGuid())).GetProperty("source").GetString());

        var rejected = await CaptureAsBrowser(world, new { clientMutationId = Guid.NewGuid(), text = "no token" }, csrf: false);
        await Problem(rejected, HttpStatusCode.Forbidden, "csrf_invalid");
        Assert.Single(await NotesOf(world, world.Alice));
    }

    [Fact]
    public async Task CAP_001_B_blank_input_is_422_and_leaves_no_note_and_no_ledger_row_so_the_id_stays_usable()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var mutationId = Guid.NewGuid();

        foreach (var body in new object[]
        {
            new { clientMutationId = mutationId },
            new { clientMutationId = mutationId, text = "" },
            new { clientMutationId = mutationId, text = "  \n\t  ", title = "  ", url = "   " },
        })
        {
            var problem = await Problem(await Capture(world.Script, body), HttpStatusCode.UnprocessableEntity, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("text", out _));
        }

        Assert.Empty(await NotesOf(world, world.Alice));
        Assert.Equal(0, await LedgerCount(world, world.Alice));

        // The refused attempts used nothing up: the same mutation ID now works.
        await Created(await Capture(world.Script, new { clientMutationId = mutationId, text = "now with text" }));
        Assert.Single(await NotesOf(world, world.Alice));
    }

    public static TheoryData<string, string> InvalidInputs => new()
    {
        { """{"clientMutationId":"MID","text":"a\u0000b"}""", "text" },
        { """{"clientMutationId":"MID","title":"a\u0000b"}""", "title" },
        { """{"clientMutationId":"MID","text":"x","url":"javascript:alert(1)"}""", "url" },
        { """{"clientMutationId":"MID","text":"x","url":"ftp://example.com/file"}""", "url" },
        { """{"clientMutationId":"MID","text":"x","url":"/relative/path"}""", "url" },
        { """{"clientMutationId":"MID","text":"x","url":"https://exa mple.com/"}""", "url" },
        { """{"clientMutationId":"MID","text":"x","url":"https://example.com/a b"}""", "url" },
        { """{"clientMutationId":"MID","text":"x","url":"https://example.com/a\u0007b"}""", "url" },
        { """{"clientMutationId":"MID","text":"x","intent":"checklist"}""", "intent" },
        { """{"clientMutationId":"MID","text":"x","intent":"reminder"}""", "intent" },
        { """{"clientMutationId":"MID","text":"x","intent":"shout"}""", "intent" },
        { """{"clientMutationId":"MID","text":"x","items":["milk"]}""", "items" },
        { """{"clientMutationId":"MID","text":"x","reminder":{"label":"x","schedule":{}}}""", "reminder" },
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public async Task CAP_001_B_invalid_input_is_422_names_the_field_and_changes_nothing(string template, string field)
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var mutationId = Guid.NewGuid();

        var response = await world.Script.SendAsync(Json(HttpMethod.Post, CapturePath, template.Replace("MID", mutationId.ToString(), StringComparison.Ordinal)));

        var problem = await Problem(response, HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
        Assert.Empty(await NotesOf(world, world.Alice));
        Assert.Empty(await TagsOf(world, world.Alice));
        Assert.Equal(0, await LedgerCount(world, world.Alice));
    }

    [Fact]
    public async Task CAP_001_B_length_limits_count_characters_and_the_text_with_its_url_must_fit_together()
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = new string('a', 100_000) }));
        var tooLong = await Problem(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = new string('a', 100_001) }), HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.True(tooLong.GetProperty("errors").TryGetProperty("text", out _));

        var emoji = string.Concat(Enumerable.Repeat("😀", 100_000)); // 200 000 UTF-16 units but 100 000 characters
        await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = emoji }));

        await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), title = new string('t', 200) }));
        await Problem(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), title = new string('t', 201) }), HttpStatusCode.UnprocessableEntity, "validation_failed");

        // The text alone fits, but with the link appended it does not.
        var nearly = await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = new string('a', 99_995), url = "https://example.com/long" });
        var problem = await Problem(nearly, HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("text", out _));
        Assert.Equal(3, (await NotesOf(world, world.Alice)).Count);
    }

    [Fact]
    public async Task CAP_001_B_malformed_requests_are_400_and_a_wrong_media_type_is_415()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var id = Guid.NewGuid();

        foreach (var json in new[]
        {
            """{"text":"no mutation id"}""",
            """{"clientMutationId":"not-a-uuid","text":"x"}""",
            $$"""{"clientMutationId":"{{id}}","text":"x","unknown":1}""",
            $$"""{"clientMutationId":"{{id}}","text":5}""",
            $$"""{"clientMutationId":"{{id}}","text":"x","tagIds":"nope"}""",
            $$"""{"clientMutationId":"{{id}}","text":"x","clientCapturedAt":"yesterday"}""",
            $$"""{"clientMutationId":"{{id}}","text":"a\ud800b"}""", // a lone surrogate is not text at all
            "[]",
            "not json",
        })
        {
            await Problem(await world.Script.SendAsync(Json(HttpMethod.Post, CapturePath, json)), HttpStatusCode.BadRequest, "invalid_request");
        }

        var plain = new HttpRequestMessage(HttpMethod.Post, CapturePath) { Content = new StringContent("text", System.Text.Encoding.UTF8, "text/plain") };
        await Problem(await world.Script.SendAsync(plain), HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
        Assert.Empty(await NotesOf(world, world.Alice));
    }

    [Fact]
    public async Task CAP_001_C_the_same_request_sent_concurrently_commits_one_note_and_every_response_is_the_original_result()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var mutationId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { clientMutationId = mutationId, text = "Buy batteries #home" });

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => full.SendAsync(Json(HttpMethod.Post, CapturePath, payload))));

        var bodies = new List<string>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.Single(bodies.Distinct()); // identical bytes: the loser of the race answers with the winner's result
        var noteId = JsonDocument.Parse(bodies[0]).RootElement.GetProperty("noteId").GetGuid();
        Assert.All(responses, r => Assert.Equal($"{Base}/notes/{noteId}", r.Headers.Location?.OriginalString));
        Assert.Single(await NotesOf(world, world.Alice));
        Assert.Equal(1, await LedgerCount(world, world.Alice));
        Assert.Single(await TagsOf(world, world.Alice)); // the new hashtag was created once
        Assert.Single(await AssignmentsOf(world, noteId));
    }

    [Fact]
    public async Task CAP_001_C_a_replay_through_another_route_with_a_later_client_timestamp_is_the_same_capture()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var mutationId = Guid.NewGuid();
        var tagA = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", """{"name":"alpha"}""")))).GetProperty("id").GetGuid();
        var tagB = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", """{"name":"beta"}""")))).GetProperty("id").GetGuid();
        using var tagged = world.TokenFor(world.Alice, "notes:read", "notes:write", "tags:read");

        var first = await Created(await Capture(tagged, new { clientMutationId = mutationId, text = "same", tagIds = new[] { tagA, tagB } }));

        // Defaults written out, tags in another order, another credential, another client clock: still the same capture.
        var second = await Created(await CaptureAsBrowser(world, new { clientMutationId = mutationId, text = "same", intent = "auto", tagIds = new[] { tagB, tagA }, clientCapturedAt = "2026-01-01T00:00:00+02:00" }));

        Assert.Equal(first.GetRawText(), second.GetRawText());
        Assert.Single(await NotesOf(world, world.Alice));
    }

    [Fact]
    public async Task CAP_001_D_the_same_mutation_id_with_different_content_is_409_and_changes_nothing()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var mutationId = Guid.NewGuid();
        var tag = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", """{"name":"alpha"}""")))).GetProperty("id").GetGuid();
        using var tagged = world.TokenFor(world.Alice, "notes:read", "notes:write", "tags:read");
        await Created(await Capture(tagged, new { clientMutationId = mutationId, text = "original" }));

        foreach (var different in new object[]
        {
            new { clientMutationId = mutationId, text = "different" },
            new { clientMutationId = mutationId, text = "original " }, // the text is compared as sent
            new { clientMutationId = mutationId, text = "original", title = "a title" },
            new { clientMutationId = mutationId, text = "original", url = "https://example.com/" },
            new { clientMutationId = mutationId, text = "original", intent = "note" },
            new { clientMutationId = mutationId, text = "original", tagIds = new[] { tag } },
        })
        {
            var problem = await Problem(await Capture(tagged, different), HttpStatusCode.Conflict, "mutation_id_reused");
            Assert.DoesNotContain("original", problem.GetRawText(), StringComparison.Ordinal);
        }

        Assert.Single(await NotesOf(world, world.Alice));
        Assert.Equal(1, await LedgerCount(world, world.Alice));
    }

    [Fact]
    public async Task CAP_001_D_a_replay_after_the_note_was_changed_trashed_and_purged_returns_the_original_ids()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var mutationId = Guid.NewGuid();
        var body = new { clientMutationId = mutationId, text = "Remember the milk" };
        var firstResponse = await Capture(world.Script, body);
        var first = await Created(firstResponse);
        var noteId = first.GetProperty("noteId").GetGuid();

        // While the note exists, the ETag follows its current version, while the body keeps the original one.
        var edited = await world.Patch(noteId, """{"body":"Remember the oat milk"}""", "\"1\"");
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var replayed = await Capture(world.Script, body);
        Assert.Equal(first.GetRawText(), (await Created(replayed)).GetRawText());
        Assert.Equal("\"2\"", Etag(replayed));
        Assert.Equal($"{Base}/notes/{noteId}", replayed.Headers.Location?.OriginalString);
        var stored = await GetResult(world.Script, mutationId);
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        Assert.Equal("\"2\"", Etag(stored));
        Assert.Equal(first.GetRawText(), (await JsonOf(stored)).GetRawText());

        // Trash, then purge it for good (a browser action).
        Assert.Equal(HttpStatusCode.OK, (await world.Action("trash", noteId, "\"2\"")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.PurgeAsBrowser(noteId, "\"3\"")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Get(noteId)).StatusCode);
        Assert.Empty(await NotesOf(world, world.Alice));

        // The ledger outlives the note: the same request still gets the same answer, without recreating anything.
        var afterPurge = await Capture(world.Script, body);
        Assert.Equal(first.GetRawText(), (await Created(afterPurge)).GetRawText());
        Assert.Equal($"{Base}/notes/{noteId}", afterPurge.Headers.Location?.OriginalString);
        Assert.Null(afterPurge.Headers.ETag); // there is no note left to have a version
        var storedAfterPurge = await GetResult(world.Script, mutationId);
        Assert.Equal(HttpStatusCode.OK, storedAfterPurge.StatusCode);
        Assert.Null(storedAfterPurge.Headers.ETag);
        Assert.Equal(first.GetRawText(), (await JsonOf(storedAfterPurge)).GetRawText());
        Assert.Empty(await NotesOf(world, world.Alice));

        // Different content under the same ID is still refused after the purge.
        await Problem(await Capture(world.Script, new { clientMutationId = mutationId, text = "something else" }), HttpStatusCode.Conflict, "mutation_id_reused");
    }

    [Fact]
    public async Task CAP_001_D_mutation_ids_belong_to_one_owner_and_another_owner_cannot_read_a_result()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var mutationId = Guid.NewGuid();
        var alices = await Created(await Capture(world.Script, new { clientMutationId = mutationId, text = "alice's private text" }));
        using var bob = world.TokenFor(world.Bob, "notes:read", "notes:write");

        var problem = await Problem(await GetResult(bob, mutationId), HttpStatusCode.NotFound, "not_found");
        Assert.DoesNotContain(alices.GetProperty("noteId").GetString()!, problem.GetRawText(), StringComparison.Ordinal);

        // The same ID is a different capture for Bob: neither a replay of Alice's nor a conflict with it.
        var bobs = await Created(await Capture(bob, new { clientMutationId = mutationId, text = "bob's note" }));
        Assert.NotEqual(alices.GetProperty("noteId").GetGuid(), bobs.GetProperty("noteId").GetGuid());
        Assert.Single(await NotesOf(world, world.Alice));
        Assert.Single(await NotesOf(world, world.Bob));
        Assert.Equal(HttpStatusCode.NotFound, (await GetResult(world.Script, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task CAP_001_scopes_capture_needs_notes_write_and_reading_a_result_needs_notes_read()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var readOnly = world.TokenFor(world.Alice, "notes:read");
        using var writeOnly = world.TokenFor(world.Alice, "notes:write");
        var mutationId = Guid.NewGuid();

        await Problem(await Capture(readOnly, new { clientMutationId = mutationId, text = "x" }), HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Empty(await NotesOf(world, world.Alice));

        await Created(await Capture(writeOnly, new { clientMutationId = mutationId, text = "x" }));
        await Problem(await GetResult(writeOnly, mutationId), HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Equal(HttpStatusCode.OK, (await GetResult(readOnly, mutationId)).StatusCode);
        await Problem(await world.Harness.NewTokenClient(null).SendAsync(Json(HttpMethod.Post, CapturePath, "{}")), HttpStatusCode.Unauthorized, "unauthenticated");
    }

    // ------------------------------------------------------------------ tags and scopes

    [Fact]
    public async Task CAP_001_choosing_tags_needs_tags_read_and_a_foreign_or_missing_tag_is_422()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var tag = await world.SeedTagAsync(world.Alice, "alpha");
        var bobsTag = await world.SeedTagAsync(world.Bob, "bob-only");
        using var withTags = world.TokenFor(world.Alice, "notes:write", "tags:read");

        var denied = await Problem(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = "x", tagIds = new[] { tag } }), HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Contains("tags:read", denied.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Empty(await NotesOf(world, world.Alice));

        var created = await Created(await Capture(withTags, new { clientMutationId = Guid.NewGuid(), text = "x", tagIds = new[] { tag } }));
        var assignment = Assert.Single(await AssignmentsOf(world, created.GetProperty("noteId").GetGuid()));
        Assert.Equal((tag, "manual"), (assignment.TagId, assignment.Origin));

        // Another owner's tag and a tag that does not exist look the same.
        var foreign = await Problem(await Capture(withTags, new { clientMutationId = Guid.NewGuid(), text = "x", tagIds = new[] { bobsTag } }), HttpStatusCode.UnprocessableEntity, "validation_failed");
        var missing = await Problem(await Capture(withTags, new { clientMutationId = Guid.NewGuid(), text = "x", tagIds = new[] { Guid.NewGuid() } }), HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal(foreign.GetProperty("errors").GetRawText(), missing.GetProperty("errors").GetRawText());
        Assert.Equal(JsonValueKind.Array, foreign.GetProperty("errors").GetProperty("tagIds").ValueKind);

        // At most 100 different tags.
        var many = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray();
        await Problem(await Capture(withTags, new { clientMutationId = Guid.NewGuid(), text = "x", tagIds = many }), HttpStatusCode.UnprocessableEntity, "validation_failed");
        await Problem(await Capture(withTags, new { clientMutationId = Guid.NewGuid(), text = "x", tagIds = new[] { tag, tag } }), HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Single(await NotesOf(world, world.Alice));
    }

    // ------------------------------------------------------------------ CAP-002

    [Fact]
    public async Task CAP_002_A_a_hashtag_creates_a_top_level_tag_the_original_text_is_kept_and_a_later_pin_word_is_no_command_and_no_tag()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        const string text = "Buy batteries #home and #pin example";

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text }));

        var noteId = result.GetProperty("noteId").GetGuid();
        var note = await NoteJson(world, noteId);
        Assert.Equal(text, note.GetProperty("originalText").GetString()); // retained exactly
        Assert.Equal("Buy batteries and #pin example", note.GetProperty("body").GetString()); // the applied tag leaves the body; #pin is not first, so it is text
        Assert.False(note.GetProperty("pinned").GetBoolean());
        Assert.Empty(WarningCodes(result));

        var tag = Assert.Single(await TagsOf(world, world.Alice)); // "home" only: #pin never becomes a tag
        Assert.Equal(("home", null, "#64748b", 0, 1L), (tag.Name, tag.ParentId, tag.Color, tag.SortOrder, tag.Version));
        var assignment = Assert.Single(await AssignmentsOf(world, noteId));
        Assert.Equal((tag.Id, "hashtag"), (assignment.TagId, assignment.Origin));
        var tags = note.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["home"], tags);
    }

    [Fact]
    public async Task CAP_002_A_a_first_word_pin_pins_the_note_is_removed_and_reuses_an_existing_tag_whatever_its_case()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var first = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "ordinary #Home" }));
        var home = Assert.Single(await TagsOf(world, world.Alice));
        Assert.Equal("Home", home.Name); // the first spelling is the name

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "#PIN Buy batteries #home #later" }));

        var note = await NoteJson(world, result.GetProperty("noteId").GetGuid());
        Assert.True(note.GetProperty("pinned").GetBoolean());
        Assert.Equal("Buy batteries", note.GetProperty("body").GetString());
        Assert.Equal("#PIN Buy batteries #home #later", note.GetProperty("originalText").GetString());
        var tags = await TagsOf(world, world.Alice);
        Assert.Equal(["Home", "later"], tags.Select(t => t.Name).ToArray()); // one Home, one new later, never pin
        Assert.Equal(1, tags.Single(t => t.Name == "later").SortOrder); // new top-level tags go after the existing ones
        Assert.Equal(home.Id, (await AssignmentsOf(world, result.GetProperty("noteId").GetGuid())).Single(a => a.TagId == home.Id).TagId);
        Assert.NotEqual(first.GetProperty("noteId").GetGuid(), result.GetProperty("noteId").GetGuid());
    }

    [Fact]
    public async Task CAP_002_A_a_hashtag_only_reuses_a_top_level_tag_never_one_below_another()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var parent = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", """{"name":"work"}""")))).GetProperty("id").GetGuid();
        var child = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", $$"""{"name":"deep","parentId":"{{parent}}"}""")))).GetProperty("id").GetGuid();

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "#deep thoughts" }));

        var tags = await TagsOf(world, world.Alice);
        Assert.Equal(3, tags.Count); // the nested "deep" is not a top-level name, so a top-level "deep" is created
        var created = tags.Single(t => t.Name == "deep" && t.ParentId is null);
        Assert.NotEqual(child, created.Id);
        Assert.Equal(created.Id, Assert.Single(await AssignmentsOf(world, result.GetProperty("noteId").GetGuid())).TagId);
    }

    [Fact]
    public async Task CAP_002_A_an_explicit_tag_that_is_also_a_hashtag_stays_manual_and_leaves_the_text_once()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var garden = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", """{"name":"Garden"}""")))).GetProperty("id").GetGuid();
        using var tagged = world.TokenFor(world.Alice, "notes:read", "notes:write", "tags:read");

        var result = await Created(await Capture(tagged, new { clientMutationId = Guid.NewGuid(), text = "Water the #garden and the #GARDEN again", tagIds = new[] { garden } }));

        var noteId = result.GetProperty("noteId").GetGuid();
        var assignment = Assert.Single(await AssignmentsOf(world, noteId));
        Assert.Equal((garden, "manual"), (assignment.TagId, assignment.Origin));
        Assert.Equal("Water the and the again", (await NoteJson(world, noteId)).GetProperty("body").GetString());
        Assert.Single(await TagsOf(world, world.Alice));
    }

    [Fact]
    public async Task CAP_002_A_a_pin_alone_or_a_createlist_is_kept_as_a_plain_note_with_a_warning()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);

        var pin = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "#pin" }));
        Assert.Equal(["command_unrecognized"], WarningCodes(pin));
        var pinNote = await NoteJson(world, pin.GetProperty("noteId").GetGuid());
        Assert.Equal("#pin", pinNote.GetProperty("body").GetString());
        Assert.False(pinNote.GetProperty("pinned").GetBoolean());

        var list = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "#createlist Groceries" }));
        Assert.Equal(["command_unrecognized"], WarningCodes(list));
        Assert.Equal("#createlist Groceries", (await NoteJson(world, list.GetProperty("noteId").GetGuid())).GetProperty("body").GetString());
        Assert.Empty(await TagsOf(world, world.Alice));
    }

    [Fact]
    public async Task CAP_002_A_a_capture_of_only_hashtags_keeps_them_in_the_text_so_the_note_is_never_blank()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "#home #errands" }));

        var noteId = result.GetProperty("noteId").GetGuid();
        Assert.Equal("#home #errands", (await NoteJson(world, noteId)).GetProperty("body").GetString());
        Assert.Equal(2, (await AssignmentsOf(world, noteId)).Count); // the tags are still applied
    }

    [Fact]
    public async Task CAP_002_B_urls_fragments_code_escaped_hashes_and_numbers_are_never_tags()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var text = string.Join('\n',
            "See https://example.com/page#section and http://example.org/#top",
            "Run `git commit -m #fix` first, then ``a # `b` #c``",
            "```",
            "#insideFence",
            "```",
            @"Literal \#notatag and issue #123 and C#",
            "foo#bar and a trailing #");

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text }));

        var noteId = result.GetProperty("noteId").GetGuid();
        Assert.Empty(await TagsOf(world, world.Alice));
        Assert.Empty(await AssignmentsOf(world, noteId));
        var note = await NoteJson(world, noteId);
        Assert.Equal(text, note.GetProperty("body").GetString()); // nothing was removed
        Assert.Equal(text, note.GetProperty("originalText").GetString());
        Assert.Empty(WarningCodes(result));
    }

    [Fact]
    public async Task CAP_002_B_the_note_intent_skips_the_parser_but_still_applies_explicit_tags()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var tag = (await JsonOf(await full.SendAsync(Json(HttpMethod.Post, $"{Base}/tags", """{"name":"alpha"}""")))).GetProperty("id").GetGuid();
        using var tagged = world.TokenFor(world.Alice, "notes:read", "notes:write", "tags:read");

        var result = await Created(await Capture(tagged, new { clientMutationId = Guid.NewGuid(), text = "  #pin literal #home text  ", intent = "note", tagIds = new[] { tag } }));

        var noteId = result.GetProperty("noteId").GetGuid();
        var note = await NoteJson(world, noteId);
        Assert.Equal("#pin literal #home text", note.GetProperty("body").GetString()); // only the outer whitespace goes
        Assert.Equal("  #pin literal #home text  ", note.GetProperty("originalText").GetString()); // the original is kept exactly
        Assert.False(note.GetProperty("pinned").GetBoolean());
        Assert.Equal([tag], (await AssignmentsOf(world, noteId)).Select(a => a.TagId).ToArray());
        Assert.Single(await TagsOf(world, world.Alice)); // no "home" tag
        Assert.Empty(WarningCodes(result));
    }

    [Fact]
    public async Task CAP_002_concurrent_captures_of_the_same_new_hashtag_create_one_tag_and_tag_every_note()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Capture(full, new { clientMutationId = Guid.NewGuid(), text = $"note {i} #shared" })));

        var noteIds = new List<Guid>();
        foreach (var response in responses)
        {
            noteIds.Add((await Created(response)).GetProperty("noteId").GetGuid());
        }

        var tag = Assert.Single(await TagsOf(world, world.Alice));
        Assert.Equal("shared", tag.Name);
        Assert.Equal(8, noteIds.Distinct().Count());
        foreach (var noteId in noteIds)
        {
            Assert.Equal(tag.Id, Assert.Single(await AssignmentsOf(world, noteId)).TagId);
        }
    }

    [Fact]
    public async Task CAP_002_without_tags_write_a_hashtag_that_would_create_a_tag_stays_in_the_text_with_a_warning_but_an_existing_tag_still_applies()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await world.SeedTagAsync(world.Alice, "home");
        using var noteWriter = world.TokenFor(world.Alice, "notes:read", "notes:write");

        var result = await Created(await Capture(noteWriter, new { clientMutationId = Guid.NewGuid(), text = "Call about #home and #brandnew" }));

        var noteId = result.GetProperty("noteId").GetGuid();
        Assert.Equal(["tag_not_created"], WarningCodes(result));
        Assert.Equal("Call about and #brandnew", (await NoteJson(world, noteId)).GetProperty("body").GetString());
        Assert.Equal(["home"], (await TagsOf(world, world.Alice)).Select(t => t.Name).ToArray()); // no new tag
        Assert.Single(await AssignmentsOf(world, noteId));
    }

    [Fact]
    public async Task CAP_002_hashtags_beyond_100_on_one_note_stay_in_the_text_with_a_warning()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        var text = string.Join(' ', Enumerable.Range(1, 101).Select(i => $"#t{i}"));

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text }));

        var noteId = result.GetProperty("noteId").GetGuid();
        Assert.Equal(["tag_limit_reached"], WarningCodes(result));
        Assert.Equal(100, (await AssignmentsOf(world, noteId)).Count);
        Assert.Equal(100, (await TagsOf(world, world.Alice)).Count);
        Assert.Equal("#t101", (await NoteJson(world, noteId)).GetProperty("body").GetString());
    }

    [Fact]
    public async Task CAP_002_when_the_owner_already_has_the_most_tags_a_new_hashtag_stays_in_the_text_with_a_warning()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        await using (var db = world.Harness.Db())
        {
            var now = world.Harness.Clock.GetCurrentInstant();
            db.Tags.AddRange(Enumerable.Range(0, TagRules.MaxTagsPerOwner - 1).Select(i => new Tag
            {
                Id = Guid.NewGuid(),
                OwnerId = world.Alice,
                Name = $"seed{i}",
                NormalizedName = $"seed{i}",
                SortOrder = i,
                CreatedAt = now,
                UpdatedAt = now,
            }));
            await db.SaveChangesAsync();
        }

        var result = await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), text = "#last #overflow" }));

        Assert.Equal(["tag_limit_reached"], WarningCodes(result));
        Assert.Equal(TagRules.MaxTagsPerOwner, (await TagsOf(world, world.Alice)).Count);
        Assert.Equal("#overflow", (await NoteJson(world, result.GetProperty("noteId").GetGuid())).GetProperty("body").GetString());
    }

    [Fact]
    public async Task CAP_001_a_captured_note_is_listed_with_its_tag_and_is_filterable_like_any_other_note()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var full = Full(world);
        await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), title = "Batteries", text = "Buy some #home" }));
        await Created(await Capture(full, new { clientMutationId = Guid.NewGuid(), title = "Other", text = "no tags here" }));
        var home = Assert.Single(await TagsOf(world, world.Alice));

        var response = await full.SendAsync(Json(HttpMethod.Get, $"{Base}/notes?tagIds={home.Id}", null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonOf(response)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(["Batteries"], items.Select(n => n.GetProperty("title").GetString()!).ToArray());
    }

    [Fact]
    public async Task CAP_001_the_ledger_and_the_logs_hold_no_note_text()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        const string secret = "Zebra-correct-horse-battery-staple";

        var result = await Created(await Capture(world.Script, new { clientMutationId = Guid.NewGuid(), text = $"{secret} #zebra-tag", url = "https://example.com/zebra-secret-path" }));

        await using var db = world.Harness.Db();
        var entry = await db.CaptureLedger.IgnoreQueryFilters().SingleAsync(e => e.OwnerId == world.Alice);
        Assert.DoesNotContain("Zebra", entry.Result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("zebra", entry.Fingerprint, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(64, entry.Fingerprint.Length);
        Assert.DoesNotContain("Zebra", result.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var logs = string.Join('\n', world.Harness.Host.Logs.Lines);
        Assert.NotEmpty(world.Harness.Host.Logs.Lines);
        Assert.DoesNotContain("Zebra", logs, StringComparison.OrdinalIgnoreCase); // neither the text, the hashtag nor the link
    }
}
