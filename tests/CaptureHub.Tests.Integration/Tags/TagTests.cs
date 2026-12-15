using System.Net;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Domain.Notes;
using CaptureHub.Tests.Integration.Notes;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using static CaptureHub.Tests.Integration.Notes.NoteWorld;

namespace CaptureHub.Tests.Integration.Tags;

/// <summary>T05: nested tags (TAG-001), assignment and filtering (TAG-002), through the real HTTP pipeline and PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class TagTests(PostgresFixture postgres)
{
    private static string TagsPath => $"{Base}/tags";

    private static readonly string[] AliceScopes = ["notes:read", "notes:write", "notes:delete", "tags:read", "tags:write"];

    private static HttpRequestMessage Req(HttpMethod method, string path, string? json = null, string? ifMatch = null, string? key = null) =>
        Json(method, path, json, ifMatch, key);

    private static Task<HttpResponseMessage> PostTag(HttpClient client, object body, string? key = null) =>
        client.SendAsync(Req(HttpMethod.Post, TagsPath, JsonSerializer.Serialize(body), key: key));

    private static Task<HttpResponseMessage> PatchTag(HttpClient client, Guid id, object body, string? ifMatch) =>
        client.SendAsync(Req(HttpMethod.Patch, $"{TagsPath}/{id}", JsonSerializer.Serialize(body), ifMatch));

    private static Task<HttpResponseMessage> DeleteTag(HttpClient client, Guid id, string? ifMatch) =>
        client.SendAsync(Req(HttpMethod.Delete, $"{TagsPath}/{id}", null, ifMatch));

    private static async Task<(Guid Id, long Version)> NewTag(HttpClient client, string name, Guid? parent = null, string? color = null)
    {
        var response = await PostTag(client, new { name, parentId = parent, color });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonOf(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("version").GetInt64());
    }

    private static async Task<List<JsonElement>> AllTags(HttpClient client)
    {
        var all = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var response = await client.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=100" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await JsonOf(response);
            all.AddRange(page.GetProperty("items").EnumerateArray().Select(e => e.Clone()));
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        return all;
    }

    private static async Task<List<string>> Names(HttpClient client) => [.. (await AllTags(client)).Select(t => t.GetProperty("name").GetString()!)];

    private static async Task<JsonElement> ProblemOf(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return await JsonOf(response);
    }

    private static async Task<List<string>> NoteTitles(HttpClient client, string query)
    {
        var response = await client.SendAsync(Req(HttpMethod.Get, $"{Base}/notes?{query}&limit=100"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonOf(response)).GetProperty("items").EnumerateArray().Select(n => n.GetProperty("title").GetString()!).Order()];
    }

    private static string Ids(params Guid[] ids) => string.Join('&', ids.Select(id => $"tagIds={id}"));

    // ------------------------------------------------------------------ TAG-001

    [Fact]
    public async Task TAG_001_A_create_a_child_rename_and_move_keeps_a_correct_tree_unique_names_and_the_colour()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);

        var homeResponse = await PostTag(alice, new { name = "  Home  " });
        Assert.Equal(HttpStatusCode.Created, homeResponse.StatusCode);
        var home = await JsonOf(homeResponse);
        var homeId = home.GetProperty("id").GetGuid();
        Assert.Equal("Home", home.GetProperty("name").GetString());            // outer whitespace is trimmed
        Assert.Equal("#64748b", home.GetProperty("color").GetString());        // the spec's default
        Assert.Equal(JsonValueKind.Null, home.GetProperty("parentId").ValueKind);
        Assert.Equal(0, home.GetProperty("sortOrder").GetInt32());
        Assert.Equal(1, home.GetProperty("version").GetInt64());
        Assert.Equal("\"1\"", Etag(homeResponse));
        Assert.Equal($"{TagsPath}/{homeId}", homeResponse.Headers.Location?.OriginalString);

        var repairs = await PostTag(alice, new { name = "Repairs", parentId = homeId, color = "#FF8800" });
        Assert.Equal(HttpStatusCode.Created, repairs.StatusCode);
        var repairsJson = await JsonOf(repairs);
        var repairsId = repairsJson.GetProperty("id").GetGuid();
        Assert.Equal("#FF8800", repairsJson.GetProperty("color").GetString());  // stored as given
        Assert.Equal(homeId, repairsJson.GetProperty("parentId").GetGuid());

        Assert.Equal(["Home", "Repairs"], await Names(alice));                  // parents come before their children

        // Rename: the version moves and the colour and parent stay.
        var renamed = await PatchTag(alice, repairsId, new { name = "Fixes" }, "\"1\"");
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var renamedJson = await JsonOf(renamed);
        Assert.Equal(("Fixes", "#FF8800", 2L), (renamedJson.GetProperty("name").GetString(), renamedJson.GetProperty("color").GetString(), renamedJson.GetProperty("version").GetInt64()));
        Assert.Equal("\"2\"", Etag(renamed));

        // Move to the top level (explicit null), then back under Home.
        var toRoot = await PatchTag(alice, repairsId, new { parentId = (Guid?)null }, "\"2\"");
        Assert.Equal(HttpStatusCode.OK, toRoot.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonOf(toRoot)).GetProperty("parentId").ValueKind);
        var back = await PatchTag(alice, repairsId, new { parentId = homeId, sortOrder = 7 }, "\"3\"");
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        var backJson = await JsonOf(back);
        Assert.Equal((homeId, 7, 4L), (backJson.GetProperty("parentId").GetGuid(), backJson.GetProperty("sortOrder").GetInt32(), backJson.GetProperty("version").GetInt64()));

        // Sibling names are unique after Unicode normalization and case folding, at the top level too.
        foreach (var clash in new[] { "home", "HOME", "Ｈｏｍｅ" })
        {
            var duplicate = await PostTag(alice, new { name = clash });
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.Equal("conflict", (await JsonOf(duplicate)).GetProperty("code").GetString());
        }

        // The same name under a different parent is fine.
        var other = await NewTag(alice, "Garden");
        Assert.Equal(HttpStatusCode.Created, (await PostTag(alice, new { name = "Fixes", parentId = other.Id })).StatusCode);

        // A rename onto a sibling is refused and changes nothing.
        var clashing = await PatchTag(alice, repairsId, new { name = "FIXES" }, "\"4\"");
        Assert.Equal(HttpStatusCode.OK, clashing.StatusCode); // the same tag: only the case differs, so it renames itself
        Assert.Equal("FIXES", (await JsonOf(clashing)).GetProperty("name").GetString());
        var sibling = await NewTag(alice, "Other", homeId);
        var taken = await PatchTag(alice, sibling.Id, new { name = "fixes" }, Tag(sibling.Version));
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("Other", (await Names(alice)).Single(n => n == "Other"));

        // The default order appends: a new sibling goes after the existing ones.
        var next = await JsonOf(await PostTag(alice, new { name = "Last", parentId = homeId }));
        Assert.Equal(9, next.GetProperty("sortOrder").GetInt32());

        await using var db = world.Harness.Db();
        Assert.Equal(6, await db.Tags.IgnoreQueryFilters().CountAsync(t => t.OwnerId == world.Alice));
    }

    [Fact]
    public async Task TAG_001_B_depth_cycles_and_duplicates_are_refused_and_change_nothing()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);

        var chain = new List<(Guid Id, long Version)>();
        Guid? parent = null;
        for (var depth = 1; depth <= TagRules.MaxDepth; depth++)
        {
            var tag = await NewTag(alice, $"Level {depth}", parent);
            chain.Add(tag);
            parent = tag.Id;
        }

        var before = await AllTags(alice);

        // Depth 6.
        var tooDeep = await PostTag(alice, new { name = "Level 6", parentId = chain[^1].Id });
        var problem = await ProblemOf(tooDeep, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation_failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("parentId", out _));

        // A cycle: a tag under itself, and a tag under its own descendant.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PatchTag(alice, chain[0].Id, new { parentId = chain[0].Id }, Tag(chain[0].Version))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PatchTag(alice, chain[0].Id, new { parentId = chain[2].Id }, Tag(chain[0].Version))).StatusCode);

        // A move that would push a subtree past depth 5: a second root three levels deep, and level 3 (itself 3 levels tall) under it.
        var other = await NewTag(alice, "Other root");
        var child = await NewTag(alice, "Other child", other.Id);
        var grandchild = await NewTag(alice, "Other grandchild", child.Id);
        var tooTall = await PatchTag(alice, chain[2].Id, new { parentId = grandchild.Id }, Tag(chain[2].Version)); // 3 + 3 = 6 levels
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooTall.StatusCode);
        var fits = await PatchTag(alice, chain[2].Id, new { parentId = child.Id }, Tag(chain[2].Version));         // 2 + 3 = 5 levels
        Assert.Equal(HttpStatusCode.OK, fits.StatusCode);

        // Cycles that sit well inside the depth limit, so only the cycle rule can refuse them (the 5-level chain above is also too tall).
        var shallowRoot = await NewTag(alice, "Shallow root");
        var shallowChild = await NewTag(alice, "Shallow child", shallowRoot.Id);
        foreach (var target in new[] { shallowRoot.Id, shallowChild.Id }) // under itself, then under its own child
        {
            var cycle = await ProblemOf(await PatchTag(alice, shallowRoot.Id, new { parentId = target }, Tag(shallowRoot.Version)), HttpStatusCode.UnprocessableEntity);
            Assert.Equal("A tag cannot be moved under itself or one of its own child tags.", cycle.GetProperty("errors").GetProperty("parentId")[0].GetString());
        }

        // Duplicate sibling, and an unknown parent, and a parent that is not mine.
        Assert.Equal(HttpStatusCode.Conflict, (await PostTag(alice, new { name = "level 1" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostTag(alice, new { name = "Orphan", parentId = Guid.NewGuid() })).StatusCode);

        // Nothing above changed anything except the one legal move.
        var after = await AllTags(alice);
        Assert.Equal(before.Count + 5, after.Count);
        Assert.Equal(before.Single(t => t.GetProperty("name").GetString() == "Level 1").GetProperty("version").GetInt64(),
            after.Single(t => t.GetProperty("name").GetString() == "Level 1").GetProperty("version").GetInt64());
        Assert.Equal(child.Id, after.Single(t => t.GetProperty("name").GetString() == "Level 3").GetProperty("parentId").GetGuid());
    }

    [Fact]
    public async Task TAG_001_C_deleting_a_tag_removes_its_assignments_and_moves_its_children_up()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        var grand = await NewTag(alice, "Grand");
        var parent = await NewTag(alice, "Parent", grand.Id);
        var childOne = await NewTag(alice, "One", parent.Id);
        var childTwo = await NewTag(alice, "Two", parent.Id);

        var onParent = await JsonOf(await world.Create(JsonSerializer.Serialize(new { body = "on parent", title = "on parent", tagIds = new[] { parent.Id } }), client: alice));
        var onBoth = await JsonOf(await world.Create(JsonSerializer.Serialize(new { body = "on both", title = "on both", tagIds = new[] { parent.Id, childOne.Id } }), client: alice));
        var untouched = await JsonOf(await world.Create(JsonSerializer.Serialize(new { body = "other", title = "other", tagIds = new[] { childTwo.Id } }), client: alice));

        // The precondition comes first.
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await DeleteTag(alice, parent.Id, null)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await DeleteTag(alice, parent.Id, "\"99\"")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DeleteTag(alice, parent.Id, "1")).StatusCode);
        Assert.Equal(4, (await AllTags(alice)).Count);

        var deleted = await DeleteTag(alice, parent.Id, Tag(parent.Version));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var tags = await AllTags(alice);
        Assert.Equal(["Grand", "One", "Two"], tags.Select(t => t.GetProperty("name").GetString()!).ToArray());
        Assert.All(tags.Where(t => t.GetProperty("name").GetString() != "Grand"), t => Assert.Equal(grand.Id, t.GetProperty("parentId").GetGuid())); // moved up one level
        Assert.All(tags.Where(t => t.GetProperty("name").GetString() != "Grand"), t => Assert.Equal(2, t.GetProperty("version").GetInt64()));          // each child changed

        // The assignment is gone from the notes that had it; their other tags stay, and their versions moved.
        var first = await JsonOf(await world.Get(onParent.GetProperty("id").GetGuid(), alice));
        Assert.Empty(first.GetProperty("tags").EnumerateArray());
        Assert.Equal(2, first.GetProperty("version").GetInt64());
        var both = await JsonOf(await world.Get(onBoth.GetProperty("id").GetGuid(), alice));
        Assert.Equal([childOne.Id], both.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToArray());
        Assert.Equal(2, both.GetProperty("version").GetInt64());
        Assert.Equal(1, (await JsonOf(await world.Get(untouched.GetProperty("id").GetGuid(), alice))).GetProperty("version").GetInt64()); // never carried the tag

        await using var db = world.Harness.Db();
        Assert.Equal(0, await db.NoteTags.IgnoreQueryFilters().CountAsync(l => l.TagId == parent.Id));
        Assert.Equal(1, await db.AuditEvents.IgnoreQueryFilters().CountAsync(e => e.Action == "tag_deleted" && e.OwnerId == world.Alice));

        // Gone means gone, and a second delete is a plain 404.
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteTag(alice, parent.Id, Tag(parent.Version))).StatusCode);
    }

    [Fact]
    public async Task TAG_001_C_deleting_is_refused_when_moving_the_children_up_would_duplicate_a_name()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        var root = await NewTag(alice, "Root");
        var middle = await NewTag(alice, "Middle", root.Id);
        var twinNextToMiddle = await NewTag(alice, "Twin", root.Id);
        var twinBelowMiddle = await NewTag(alice, "twin", middle.Id);
        var note = await JsonOf(await world.Create(JsonSerializer.Serialize(new { body = "x", tagIds = new[] { middle.Id } }), client: alice));
        var before = await AllTags(alice);

        var refused = await DeleteTag(alice, middle.Id, Tag(middle.Version));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var after = await AllTags(alice);
        Assert.Equal(before.Select(t => t.ToString()), after.Select(t => t.ToString())); // nothing changed, not even a version
        Assert.Single((await JsonOf(await world.Get(note.GetProperty("id").GetGuid(), alice))).GetProperty("tags").EnumerateArray()); // the note kept its tag
        Assert.Equal(1, (await JsonOf(await world.Get(note.GetProperty("id").GetGuid(), alice))).GetProperty("version").GetInt64());

        // After renaming the child the delete goes through.
        Assert.Equal(HttpStatusCode.OK, (await PatchTag(alice, twinBelowMiddle.Id, new { name = "Different" }, Tag(twinBelowMiddle.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteTag(alice, middle.Id, Tag(middle.Version))).StatusCode);
        _ = twinNextToMiddle;
    }

    [Fact]
    public async Task Invalid_names_colours_and_bodies_are_refused_and_an_empty_or_unchanged_patch_keeps_the_version()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);

        foreach (var bad in new[] { "", "   ", new string('x', 65), "line\nbreak", "tab\there", "nul\0char" })
        {
            var response = await PostTag(alice, new { name = bad });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.True((await JsonOf(response)).GetProperty("errors").TryGetProperty("name", out _));
        }

        Assert.Equal(HttpStatusCode.Created, (await PostTag(alice, new { name = new string('é', 64) })).StatusCode); // 64 characters, however many bytes
        foreach (var color in new[] { "red", "#12345", "#1234567", "#GGGGGG", "123456" })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostTag(alice, new { name = "Coloured", color })).StatusCode);
        }

        // Unknown fields, wrong types and an owner smuggled into the body are 400s.
        foreach (var raw in new[] { "{\"name\":\"x\",\"ownerId\":\"" + world.Bob + "\"}", "{\"name\":5}", "{\"name\":\"x\",\"extra\":1}", "[]", "{\"parentId\":\"nope\",\"name\":\"x\"}" })
        {
            var response = await alice.SendAsync(Req(HttpMethod.Post, TagsPath, raw));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var tag = await NewTag(alice, "Steady");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await alice.SendAsync(Req(HttpMethod.Patch, $"{TagsPath}/{tag.Id}", "{}", Tag(tag.Version)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.SendAsync(Req(HttpMethod.Patch, $"{TagsPath}/{tag.Id}", "{\"name\":\"a\",\"name\":\"b\"}", Tag(tag.Version)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.SendAsync(Req(HttpMethod.Patch, $"{TagsPath}/{tag.Id}", "{\"version\":3}", Tag(tag.Version)))).StatusCode);

        var noop = await PatchTag(alice, tag.Id, new { name = "Steady", color = "#64748b" }, Tag(tag.Version));
        Assert.Equal(HttpStatusCode.OK, noop.StatusCode);
        Assert.Equal(1, (await JsonOf(noop)).GetProperty("version").GetInt64()); // nothing changed, so nothing moved
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await PatchTag(alice, tag.Id, new { name = "Other" }, null)).StatusCode);
    }

    [Fact]
    public async Task Two_editors_with_the_same_version_cannot_both_win_and_concurrent_creates_of_one_name_make_one_tag()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        var tag = await NewTag(alice, "Shared");

        var results = await Task.WhenAll(
            PatchTag(alice, tag.Id, new { color = "#111111" }, Tag(tag.Version)),
            PatchTag(alice, tag.Id, new { color = "#222222" }, Tag(tag.Version)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], results.Select(r => r.StatusCode).Order().ToArray());
        Assert.Equal("\"2\"", Etag(results.Single(r => r.StatusCode == HttpStatusCode.PreconditionFailed))); // the version to reload

        var creates = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PostTag(alice, new { name = "Racy" })));
        Assert.Equal(1, creates.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, creates.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, (await Names(alice)).Count(n => n == "Racy"));
    }

    [Fact]
    public async Task A_create_retried_with_the_same_key_returns_the_original_response_and_a_different_body_is_409()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);

        var first = await PostTag(alice, new { name = "Once" }, key: "tag-key-0001");
        var second = await PostTag(alice, new { name = "Once" }, key: "tag-key-0001");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync()); // byte for byte
        Assert.Equal(Etag(first), Etag(second));
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Single(await AllTags(alice));

        var other = await PostTag(alice, new { name = "Twice" }, key: "tag-key-0001");
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("idempotency_key_reused", (await JsonOf(other)).GetProperty("code").GetString());
        Assert.Single(await AllTags(alice));
    }

    [Fact]
    public async Task The_limit_of_500_tags_is_enforced()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        await using (var db = world.Harness.Db())
        {
            var now = world.Harness.Clock.GetCurrentInstant();
            db.Tags.AddRange(Enumerable.Range(0, TagRules.MaxTagsPerOwner).Select(i => new Tag
            {
                Id = Guid.NewGuid(),
                OwnerId = world.Alice,
                Name = $"t{i}",
                NormalizedName = $"t{i}",
                CreatedAt = now,
                UpdatedAt = now,
            }));
            await db.SaveChangesAsync();
        }

        var response = await PostTag(alice, new { name = "one too many" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(TagRules.MaxTagsPerOwner, (await AllTags(alice)).Count);
    }

    // ------------------------------------------------------------------ pagination

    [Fact]
    public async Task Tags_are_listed_in_tree_order_in_pages_and_a_cursor_only_works_for_its_owner()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        using var bob = world.TokenFor(world.Bob, AliceScopes);
        var b = await NewTag(alice, "B");
        var a = await NewTag(alice, "A");
        await PatchTag(alice, b.Id, new { sortOrder = -5 }, Tag(b.Version)); // an explicit sort order beats the name
        var a1 = await NewTag(alice, "A1", a.Id);
        var a2 = await NewTag(alice, "A2", a.Id);
        await NewTag(alice, "A1a", a1.Id);
        await NewTag(alice, "C");
        _ = a2;

        Assert.Equal(["B", "A", "A1", "A1a", "A2", "C"], await Names(alice)); // depth first, siblings by sort order then name

        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var response = await alice.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=2" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")));
            var page = await JsonOf(response);
            Assert.True(page.GetProperty("items").GetArrayLength() <= 2);
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("name").GetString()!));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null);
        Assert.Equal(["B", "A", "A1", "A1a", "A2", "C"], seen);
        Assert.Equal(3, pages);

        var firstPage = await JsonOf(await alice.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=2")));
        var token = firstPage.GetProperty("nextCursor").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=2&cursor={Uri.EscapeDataString(token + "x")}"))).StatusCode); // tampered
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=2&cursor={Uri.EscapeDataString(token)}"))).StatusCode);    // someone else's
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await alice.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=0"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await alice.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=101"))).StatusCode);

        // If the last tag of a page is deleted before the next page is asked for, the listing carries on from where it stood.
        var afterDelete = await DeleteTag(alice, a.Id, Tag(a.Version)); // the second item of the first page (its children move up)
        Assert.Equal(HttpStatusCode.NoContent, afterDelete.StatusCode);
        var next = await JsonOf(await alice.SendAsync(Req(HttpMethod.Get, $"{TagsPath}?limit=100&cursor={Uri.EscapeDataString(token)}")));
        Assert.NotEmpty(next.GetProperty("items").EnumerateArray());
    }

    // ------------------------------------------------------------------ TAG-002

    [Fact]
    public async Task TAG_002_A_filtering_by_several_tags_means_all_of_them_by_default_and_any_of_them_on_request()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        var a = await NewTag(alice, "A");
        var b = await NewTag(alice, "B");
        await NewTag(alice, "C");

        async Task Make(string title, params Guid[] tagIds) =>
            Assert.Equal(HttpStatusCode.Created, (await world.Create(JsonSerializer.Serialize(new { body = title, title, tagIds }), client: alice)).StatusCode);
        await Make("only A", a.Id);
        await Make("only B", b.Id);
        await Make("both", a.Id, b.Id);
        await Make("neither");

        Assert.Equal(["both"], await NoteTitles(alice, Ids(a.Id, b.Id)));                                          // the default is all
        Assert.Equal(["both"], await NoteTitles(alice, Ids(a.Id, b.Id) + "&tagMode=all"));
        Assert.Equal(["both", "only A", "only B"], await NoteTitles(alice, Ids(a.Id, b.Id) + "&tagMode=any"));    // the union
        Assert.Equal(["both", "only A"], await NoteTitles(alice, Ids(a.Id)));
        Assert.Equal(["both", "only A", "only B"], await NoteTitles(alice, Ids(a.Id) + "&tagMode=any&" + Ids(b.Id)));
        Assert.Equal(4, (await NoteTitles(alice, "status=active")).Count);                                          // no tag filter: everything

        var badMode = await alice.SendAsync(Req(HttpMethod.Get, $"{Base}/notes?{Ids(a.Id)}&tagMode=some"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badMode.StatusCode);
    }

    [Fact]
    public async Task TAG_002_B_a_parent_filter_includes_notes_tagged_only_with_a_child_when_descendants_are_included()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        var parent = await NewTag(alice, "P");
        var child = await NewTag(alice, "C", parent.Id);
        var grandchild = await NewTag(alice, "G", child.Id);
        var other = await NewTag(alice, "Other");

        async Task Make(string title, params Guid[] tagIds) =>
            Assert.Equal(HttpStatusCode.Created, (await world.Create(JsonSerializer.Serialize(new { body = title, title, tagIds }), client: alice)).StatusCode);
        await Make("on parent", parent.Id);
        await Make("on child only", child.Id);
        await Make("on grandchild only", grandchild.Id);
        await Make("on other", other.Id);

        Assert.Equal(["on parent"], await NoteTitles(alice, Ids(parent.Id)));
        Assert.Equal(["on parent"], await NoteTitles(alice, Ids(parent.Id) + "&includeDescendants=false"));
        Assert.Equal(["on child only", "on grandchild only", "on parent"], await NoteTitles(alice, Ids(parent.Id) + "&includeDescendants=true"));
        Assert.Equal(["on child only", "on grandchild only"], await NoteTitles(alice, Ids(child.Id) + "&includeDescendants=true"));

        // With "all", each selected tag is satisfied by itself or by one of its own descendants.
        await Make("child and other", child.Id, other.Id);
        Assert.Equal(["child and other"], await NoteTitles(alice, Ids(parent.Id, other.Id) + "&includeDescendants=true"));
        Assert.Empty(await NoteTitles(alice, Ids(parent.Id, other.Id)));

        // A cursor is bound to the filter it came from.
        var page = await JsonOf(await alice.SendAsync(Req(HttpMethod.Get, $"{Base}/notes?{Ids(parent.Id)}&includeDescendants=true&limit=1")));
        var cursor = page.GetProperty("nextCursor").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await alice.SendAsync(Req(HttpMethod.Get, $"{Base}/notes?{Ids(parent.Id)}&includeDescendants=true&limit=1&cursor={Uri.EscapeDataString(cursor)}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.SendAsync(Req(HttpMethod.Get, $"{Base}/notes?{Ids(parent.Id)}&limit=1&cursor={Uri.EscapeDataString(cursor)}"))).StatusCode);
    }

    [Fact]
    public async Task TAG_002_C_assigning_tags_with_the_current_version_replaces_the_set_and_increments_the_version()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        var a = await NewTag(alice, "A");
        var b = await NewTag(alice, "B");
        var created = await world.Create(JsonSerializer.Serialize(new { body = "tagged", tagIds = new[] { a.Id } }), client: alice);
        var id = (await JsonOf(created)).GetProperty("id").GetGuid();

        var stale = await world.Patch(id, JsonSerializer.Serialize(new { tagIds = new[] { b.Id } }), "\"7\"", client: alice);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal([a.Id], (await JsonOf(await world.Get(id, alice))).GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToArray());

        var replaced = await world.Patch(id, JsonSerializer.Serialize(new { tagIds = new[] { b.Id } }), "\"1\"", client: alice);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var note = await JsonOf(replaced);
        Assert.Equal([b.Id], note.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToArray());
        Assert.Equal(2, note.GetProperty("version").GetInt64());

        // Replacing with the same set changes nothing, and an empty array removes every tag.
        Assert.Equal(2, (await JsonOf(await world.Patch(id, JsonSerializer.Serialize(new { tagIds = new[] { b.Id } }), "\"2\"", client: alice))).GetProperty("version").GetInt64());
        var cleared = await JsonOf(await world.Patch(id, JsonSerializer.Serialize(new { tagIds = Array.Empty<Guid>() }), "\"2\"", client: alice));
        Assert.Empty(cleared.GetProperty("tags").EnumerateArray());
        Assert.Equal(3, cleared.GetProperty("version").GetInt64());
    }

    // ------------------------------------------------------------------ isolation and scopes

    [Fact]
    public async Task Another_owners_tags_are_invisible_untouchable_and_indistinguishable_from_missing_ones()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var alice = world.TokenFor(world.Alice, AliceScopes);
        using var bob = world.TokenFor(world.Bob, AliceScopes);
        var bobsTag = await NewTag(bob, "Bob's private");
        var bobsChild = await NewTag(bob, "Bob's child", bobsTag.Id);
        await NewTag(alice, "Alice's");

        Assert.Equal(["Alice's"], await Names(alice));

        // Foreign IDs answer exactly like IDs that never existed.
        var missing = Guid.NewGuid();
        foreach (var id in new[] { bobsTag.Id, missing })
        {
            var patch = await PatchTag(alice, id, new { name = "mine now" }, "\"1\"");
            Assert.Equal(HttpStatusCode.NotFound, patch.StatusCode);
            var delete = await DeleteTag(alice, id, "\"1\"");
            Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
            var create = await PostTag(alice, new { name = "under it", parentId = id });
            var createProblem = await ProblemOf(create, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("The parent tag does not exist.", createProblem.GetProperty("errors").GetProperty("parentId")[0].GetString());
            var filter = await alice.SendAsync(Req(HttpMethod.Get, $"{Base}/notes?{Ids(id)}"));
            var filterProblem = await ProblemOf(filter, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("One or more tags do not exist.", filterProblem.GetProperty("errors").GetProperty("tagIds")[0].GetString());
            var assign = await world.Create(JsonSerializer.Serialize(new { body = "x", tagIds = new[] { id } }), client: alice);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, assign.StatusCode);
        }

        // Moving my tag under Bob's is the same refusal.
        var mine = await NewTag(alice, "Movable");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PatchTag(alice, mine.Id, new { parentId = bobsChild.Id }, Tag(mine.Version))).StatusCode);

        // Bob's tags are untouched.
        Assert.Equal(["Bob's private", "Bob's child"], await Names(bob));
        await using var db = world.Harness.Db();
        Assert.Equal(1, (await db.Tags.IgnoreQueryFilters().SingleAsync(t => t.Id == bobsTag.Id)).Version);
    }

    [Fact]
    public async Task Reading_needs_tags_read_and_changing_needs_tags_write()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var readOnly = world.TokenFor(world.Alice, "tags:read");
        using var notesOnly = world.TokenFor(world.Alice, "notes:read", "notes:write");
        using var full = world.TokenFor(world.Alice, AliceScopes);
        var tag = await NewTag(full, "Scoped");

        Assert.Equal(HttpStatusCode.OK, (await readOnly.SendAsync(Req(HttpMethod.Get, TagsPath))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await notesOnly.SendAsync(Req(HttpMethod.Get, TagsPath))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostTag(readOnly, new { name = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PatchTag(readOnly, tag.Id, new { name = "nope" }, Tag(tag.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteTag(readOnly, tag.Id, Tag(tag.Version))).StatusCode);
        Assert.Equal(["Scoped"], await Names(full));
    }
}
