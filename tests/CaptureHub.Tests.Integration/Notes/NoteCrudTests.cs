using System.Net;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Domain.Notes;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using static CaptureHub.Tests.Integration.Isolation.IsolationWorld;
using static CaptureHub.Tests.Integration.Notes.NoteWorld;

namespace CaptureHub.Tests.Integration.Notes;

/// <summary>T04: create, read, edit and the optimistic-concurrency contract (NTE-001).</summary>
[Collection(PostgresCollection.Name)]
public sealed class NoteCrudTests(PostgresFixture postgres)
{
    /// <summary>Awkward on purpose: leading and trailing blank lines, CRLF, tabs, Markdown, HTML, emoji, combining marks, RTL text.</summary>
    private const string AwkwardBody = "\n\n  # Title line\r\n\t- item <b>bold</b> & <script>alert(1)</script>\r\n[x](javascript:alert(1))  \n😀 é שלום\n\n";

    [Fact]
    public async Task NTE_001_A_create_retrieve_and_edit_with_the_current_ETag_keeps_the_original_and_the_body_exactly()
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var created = await world.Create(JsonSerializer.Serialize(new { body = AwkwardBody, title = "  Plans  " }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = await JsonOf(created);
        var id = note.GetProperty("id").GetGuid();
        Assert.Equal("\"1\"", Etag(created));
        Assert.Equal($"{Base}/notes/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal(1, note.GetProperty("version").GetInt64());
        Assert.Equal(AwkwardBody, note.GetProperty("body").GetString());      // not trimmed, not normalized, not sanitized
        Assert.Equal(AwkwardBody, note.GetProperty("originalText").GetString()); // the text as captured
        Assert.Equal("Plans", note.GetProperty("title").GetString());          // titles are labels: outer whitespace trimmed
        Assert.Equal("active", note.GetProperty("status").GetString());
        Assert.Equal("api", note.GetProperty("source").GetString());           // assigned by the transport, never by the body

        var fetched = await world.Get(id);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal("\"1\"", Etag(fetched));
        Assert.Equal(AwkwardBody, (await JsonOf(fetched)).GetProperty("body").GetString());

        const string edited = "  edited body\r\nwith  two spaces and a trailing tab\t";
        var patched = await world.Patch(id, JsonSerializer.Serialize(new { body = edited }), Etag(fetched));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var after = await JsonOf(patched);
        Assert.Equal("\"2\"", Etag(patched));                                       // the version increments on every change
        Assert.Equal(2, after.GetProperty("version").GetInt64());
        Assert.Equal(edited, after.GetProperty("body").GetString());               // body exact
        Assert.Equal(AwkwardBody, after.GetProperty("originalText").GetString());  // original untouched by edits
        Assert.Equal("Plans", after.GetProperty("title").GetString());             // omitted fields stay as they were
        Assert.True(after.GetProperty("updatedAt").GetDateTimeOffset() >= after.GetProperty("createdAt").GetDateTimeOffset());

        var row = await world.RowAsync(id);
        Assert.Equal(edited, row.Body);
        Assert.Equal(AwkwardBody, row.OriginalText);
        Assert.Equal(2, row.Version);
    }

    [Fact]
    public async Task NTE_001_B_two_editors_at_the_same_version_cannot_overwrite_each_other()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, version) = await world.NewNote("shared");

        // Both editors loaded version 1.
        var first = await world.Patch(id, "{\"body\":\"editor one\"}", Tag(version));
        var second = await world.Patch(id, "{\"body\":\"editor two\"}", Tag(version));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertProblemAsync(second, HttpStatusCode.PreconditionFailed, "precondition_failed");
        Assert.Equal("\"2\"", Etag(second)); // the current version, so the second editor can reload and merge
        Assert.Equal("editor one", (await world.RowAsync(id)).Body); // no lost edit: the first save stands, untouched

        // After reloading, the second editor's save goes through on top of the first.
        var retry = await world.Patch(id, "{\"body\":\"editor two, merged\"}", Etag(second));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(3, (await world.RowAsync(id)).Version);
    }

    [Fact]
    public async Task NTE_001_B_simultaneous_saves_from_the_same_version_let_exactly_one_win()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, version) = await world.NewNote("race");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => world.Patch(id, JsonSerializer.Serialize(new { body = $"writer {i}" }), Tag(version))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            await AssertProblemAsync(loser, HttpStatusCode.PreconditionFailed, "precondition_failed");
        }

        var row = await world.RowAsync(id);
        Assert.Equal(2, row.Version); // one change, one increment
        var winner = responses.Single(r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(row.Body, (await JsonOf(winner)).GetProperty("body").GetString());
    }

    [Fact]
    public async Task A_browser_session_creates_notes_with_source_web_and_a_script_with_source_api()
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var request = Json(HttpMethod.Post, $"{Base}/notes", "{\"body\":\"from the browser\"}");
        request.Headers.Add("X-CSRF-Token", world.Csrf);
        request.Headers.Add("Origin", CaptureHub.Tests.Integration.Support.AuthHarness.Origin);
        var fromBrowser = await world.AliceBrowser.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, fromBrowser.StatusCode);
        Assert.Equal("web", (await JsonOf(fromBrowser)).GetProperty("source").GetString());
    }

    [Fact]
    public async Task A_blank_title_is_stored_as_no_title_and_a_note_needs_text_or_a_title()
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var untitled = await world.Create("{\"body\":\"text\",\"title\":\"   \"}");
        Assert.Equal(JsonValueKind.Null, (await JsonOf(untitled)).GetProperty("title").ValueKind);

        var titleOnly = await world.Create("{\"body\":\"\",\"title\":\"Just a title\"}");
        Assert.Equal(HttpStatusCode.Created, titleOnly.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonOf(titleOnly)).GetProperty("originalText").ValueKind);

        await AssertProblemAsync(await world.Create("{\"body\":\"   \\n \"}"), HttpStatusCode.UnprocessableEntity, "validation_failed");
        await AssertProblemAsync(await world.Create("{\"body\":\"\",\"title\":\" \"}"), HttpStatusCode.UnprocessableEntity, "validation_failed");
    }

    [Theory]
    [InlineData("{}")]                                              // body is required
    [InlineData("{\"body\":null}")]
    [InlineData("{\"body\":5}")]
    [InlineData("{\"body\":\"x\",\"title\":7}")]
    [InlineData("{\"body\":\"x\",\"pinned\":\"yes\"}")]
    [InlineData("{\"body\":\"x\",\"status\":\"trash\"}")]           // unknown field
    [InlineData("{\"body\":\"x\",\"source\":\"mcp\"}")]             // the source is the transport's to assign
    [InlineData("{\"body\":\"x\",\"tagIds\":[\"not-a-uuid\"]}")]
    [InlineData("[\"x\"]")]
    [InlineData("{\"body\":\"x\"")]                                 // truncated JSON
    [InlineData("")]
    public async Task Malformed_create_bodies_are_400_and_create_nothing(string json)
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var response = await world.Create(json);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
        await using var db = world.Harness.Db();
        Assert.Equal(0, await db.Notes.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Semantically_invalid_create_bodies_are_422_with_field_errors_and_never_echo_the_input()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var secret = "secret-" + new string('x', 20);

        var tooLongBody = await world.Create(JsonSerializer.Serialize(new { body = new string('a', NoteLimits.BodyMaxLength + 1) }));
        var tooLongTitle = await world.Create(JsonSerializer.Serialize(new { body = "x", title = secret + new string('t', NoteLimits.TitleMaxLength) }));
        var nul = await world.Create("{\"body\":\"a\\u0000b\"}");
        var badType = await world.Create("{\"body\":\"x\",\"type\":\"memo\"}");
        var checklist = await world.Create("{\"body\":\"x\",\"type\":\"checklist\",\"title\":\"List\"}");

        foreach (var (response, field) in new[] { (tooLongBody, "body"), (tooLongTitle, "title"), (nul, "body"), (badType, "type"), (checklist, "type") })
        {
            await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation_failed", field);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(field, out _), $"expected an error for {field}");
        }

        Assert.DoesNotContain(secret, await tooLongTitle.Content.ReadAsStringAsync()); // errors name fields and rules, never user text

        // An unpaired surrogate is not text at all: the JSON reader refuses it before the use case sees it.
        await AssertProblemAsync(await world.Create("{\"body\":\"a\\ud800b\"}"), HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task A_note_at_exactly_the_length_limits_is_accepted_counting_characters_not_bytes()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var body = string.Concat(Enumerable.Repeat("😀", NoteLimits.BodyMaxLength)); // 100 000 characters, 400 000 bytes
        var title = new string('é', NoteLimits.TitleMaxLength);

        var response = await world.Create(JsonSerializer.Serialize(new { body, title }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(body, (await world.RowAsync((await JsonOf(response)).GetProperty("id").GetGuid())).Body);
    }

    [Fact]
    public async Task A_request_that_is_not_json_is_415()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/notes") { Content = new StringContent("{\"body\":\"x\"}", System.Text.Encoding.UTF8, "text/plain") };

        await AssertProblemAsync(await world.Script.SendAsync(request), HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
    }

    // ---- PATCH -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Patch_changes_only_the_fields_sent_and_null_clears_only_the_title()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("keep me", title: "Named");

        var titleCleared = await world.Patch(id, "{\"title\":null}", Tag(v1));
        var cleared = await JsonOf(titleCleared);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("title").ValueKind);
        Assert.Equal("keep me", cleared.GetProperty("body").GetString());

        var completed = await world.Patch(id, "{\"completed\":true}", Etag(titleCleared));
        var completedJson = await JsonOf(completed);
        Assert.True(completedJson.GetProperty("completed").GetBoolean());
        Assert.Equal("active", completedJson.GetProperty("status").GetString()); // completed notes stay active

        var pinned = await world.Patch(id, "{\"pinned\":true}", Etag(completed));
        var pinnedJson = await JsonOf(pinned);
        Assert.True(pinnedJson.GetProperty("pinned").GetBoolean());
        Assert.Equal(4, pinnedJson.GetProperty("version").GetInt64());
    }

    [Theory]
    [InlineData("{\"body\":null}")]
    [InlineData("{\"completed\":\"true\"}")]
    [InlineData("{\"pinned\":1}")]
    [InlineData("{\"status\":\"trash\"}")]
    [InlineData("{\"title\":\"a\",\"title\":\"b\"}")]   // a repeated field is ambiguous between parsers
    [InlineData("{\"tagIds\":\"x\"}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task Malformed_patch_bodies_are_400_and_change_nothing(string json)
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, version) = await world.NewNote("untouched");

        await AssertProblemAsync(await world.Patch(id, json, Tag(version)), HttpStatusCode.BadRequest, "invalid_request");

        Assert.Equal((1, "untouched"), ((await world.RowAsync(id)).Version, (await world.RowAsync(id)).Body));
    }

    [Fact]
    public async Task An_empty_patch_is_422_and_a_patch_that_changes_nothing_keeps_the_version()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, version) = await world.NewNote("same", title: "T");

        await AssertProblemAsync(await world.Patch(id, "{}", Tag(version)), HttpStatusCode.UnprocessableEntity, "validation_failed");

        var noOp = await world.Patch(id, "{\"body\":\"same\",\"title\":\"T\",\"pinned\":false}", Tag(version));
        Assert.Equal(HttpStatusCode.OK, noOp.StatusCode);
        Assert.Equal("\"1\"", Etag(noOp)); // nothing differs, so another editor's ETag stays valid
        Assert.Equal(1, (await world.RowAsync(id)).Version);
    }

    [Fact]
    public async Task A_patch_that_would_leave_a_note_without_text_and_title_is_422()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, version) = await world.NewNote("only text");

        await AssertProblemAsync(await world.Patch(id, "{\"body\":\" \"}", Tag(version)), HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal("only text", (await world.RowAsync(id)).Body);
    }

    [Fact]
    public async Task Writes_without_the_note_scope_or_with_a_stale_or_missing_precondition_change_nothing()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, version) = await world.NewNote("guarded");
        using var reader = world.TokenFor(world.Alice, "notes:read");

        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"x\"}", Tag(version), client: reader), HttpStatusCode.Forbidden, "insufficient_scope");
        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"x\"}", null), HttpStatusCode.PreconditionRequired, "precondition_required");
        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"x\"}", "W/\"1\""), HttpStatusCode.BadRequest, "invalid_request");
        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"x\"}", "\"1\", \"2\""), HttpStatusCode.BadRequest, "invalid_request");
        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"x\"}", "*"), HttpStatusCode.BadRequest, "invalid_request");
        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"x\"}", "\"9\""), HttpStatusCode.PreconditionFailed, "precondition_failed");

        Assert.Equal("guarded", (await world.RowAsync(id)).Body);
    }

    // ---- tags on notes -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Tags_are_assigned_replaced_and_validated_as_the_callers_own()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var home = await world.SeedTagAsync(world.Alice, "home");
        var work = await world.SeedTagAsync(world.Alice, "work");
        var bobs = await world.SeedTagAsync(world.Bob, "bobs");

        var created = await world.Create($"{{\"body\":\"tagged\",\"tagIds\":[\"{home}\"]}}");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = await JsonOf(created);
        var id = note.GetProperty("id").GetGuid();
        Assert.Equal(["home"], note.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));

        var replaced = await world.Patch(id, $"{{\"tagIds\":[\"{work}\"]}}", Etag(created));
        Assert.Equal(["work"], (await JsonOf(replaced)).GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(2, (await world.RowAsync(id)).Version);

        // Another owner's tag and a tag that does not exist are indistinguishable.
        var foreign = await world.Patch(id, $"{{\"tagIds\":[\"{bobs}\"]}}", Etag(replaced));
        var missing = await world.Patch(id, $"{{\"tagIds\":[\"{Guid.NewGuid()}\"]}}", Etag(replaced));
        await AssertProblemAsync(foreign, HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal(await foreign.Content.ReadAsStringAsync() is var f ? Strip(f) : "", Strip(await missing.Content.ReadAsStringAsync()));
        await AssertProblemAsync(await world.Create($"{{\"body\":\"x\",\"tagIds\":[\"{home}\",\"{home}\"]}}"), HttpStatusCode.UnprocessableEntity, "validation_failed");

        var cleared = await world.Patch(id, "{\"tagIds\":[]}", Etag(replaced));
        Assert.Empty((await JsonOf(cleared)).GetProperty("tags").EnumerateArray());
        await using var db = world.Harness.Db();
        Assert.Equal(0, await db.NoteTags.IgnoreQueryFilters().CountAsync(nt => nt.NoteId == id));
        Assert.Equal(0, await db.NoteTags.IgnoreQueryFilters().CountAsync(nt => nt.TagId == bobs));
    }

    private static string Strip(string problem) => System.Text.RegularExpressions.Regex.Replace(problem, "\"traceId\":\"[^\"]*\"", "");

    // ---- reading -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Another_owners_note_is_404_for_every_operation_and_stays_untouched()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var bob = world.TokenFor(world.Bob, "notes:read", "notes:write", "notes:delete");
        var bobsNote = await JsonOf(await world.Create("{\"body\":\"bob's private text\"}", client: bob));
        var id = bobsNote.GetProperty("id").GetGuid();

        foreach (var response in new[]
        {
            await world.Get(id),
            await world.Patch(id, "{\"body\":\"hijack\"}", "\"1\""),
            await world.Action("archive", id, "\"1\""),
            await world.Action("trash", id, "\"1\""),
            await world.Action("restore", id, "\"1\""),
            await world.PurgeAsBrowser(id, "\"1\""),
        })
        {
            await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
            Assert.DoesNotContain("bob's private text", await response.Content.ReadAsStringAsync());
        }

        var row = await world.RowAsync(id);
        Assert.Equal((1, "active", "bob's private text"), (row.Version, row.Status, row.Body));
    }

    [Fact]
    public async Task Time_stamps_come_from_the_injected_clock_and_are_utc_instants()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        world.Harness.Clock.Advance(Duration.FromDays(3));
        var expected = world.Harness.Clock.GetCurrentInstant();

        var created = await JsonOf(await world.Create("{\"body\":\"timed\"}"));

        Assert.Equal(expected, Instant.FromDateTimeOffset(created.GetProperty("createdAt").GetDateTimeOffset()));
        Assert.EndsWith("Z", created.GetProperty("createdAt").GetString());
    }
}
