using System.Net;
using System.Text.Json;
using CaptureHub.Domain.Notes;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using static CaptureHub.Tests.Integration.Isolation.IsolationWorld;
using static CaptureHub.Tests.Integration.Notes.NoteWorld;

namespace CaptureHub.Tests.Integration.Notes;

/// <summary>T04: listing, filters, sorting and cursor pagination.</summary>
[Collection(PostgresCollection.Name)]
public sealed class NoteListTests(PostgresFixture postgres)
{
    private static readonly Instant T0 = Instant.FromUtc(2026, 3, 1, 12, 0);

    private static async Task<Guid> SeedAsync(NoteWorld world, Guid owner, string title, Instant createdAt, string status = NoteStatus.Active,
        bool pinned = false, bool completed = false, string type = NoteType.Note, long rank = 0, string body = "body", Guid? id = null)
    {
        await using var db = world.Harness.Db();
        var note = new Note
        {
            Id = id ?? Guid.NewGuid(),
            OwnerId = owner,
            Title = title,
            Body = body,
            Status = status,
            Pinned = pinned,
            Completed = completed,
            Type = type,
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
            ManualRank = rank,
            TrashedAt = status == NoteStatus.Trash ? createdAt : null,
            ArchivedAt = status == NoteStatus.Archived ? createdAt : null,
        };
        db.Notes.Add(note);
        await db.SaveChangesAsync();
        return note.Id;
    }

    private static async Task<(JsonElement Page, HttpResponseMessage Response)> ListAsync(NoteWorld world, string query = "", HttpClient? client = null)
    {
        var response = await (client ?? world.Script).GetAsync($"{Base}/notes{query}");
        return response.IsSuccessStatusCode ? (await JsonOf(response), response) : (default, response);
    }

    private static string[] Titles(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!)];

    [Fact]
    public async Task The_default_list_is_active_notes_pinned_first_then_newest_and_never_includes_archive_or_trash()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await SeedAsync(world, world.Alice, "old", T0);
        await SeedAsync(world, world.Alice, "new", T0 + Duration.FromHours(2));
        await SeedAsync(world, world.Alice, "pinned old", T0 - Duration.FromDays(5), pinned: true);
        await SeedAsync(world, world.Alice, "archived", T0 + Duration.FromHours(3), NoteStatus.Archived);
        await SeedAsync(world, world.Alice, "trashed", T0 + Duration.FromHours(4), NoteStatus.Trash);
        await SeedAsync(world, world.Bob, "bob's", T0 + Duration.FromHours(5));

        var (page, _) = await ListAsync(world);

        Assert.Equal(["pinned old", "new", "old"], Titles(page));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    [Theory]
    [InlineData("status=archived", new[] { "archived" })]
    [InlineData("status=trash", new[] { "trashed" })]
    [InlineData("status=all", new[] { "trashed", "archived", "done", "plain", "list" })]
    [InlineData("type=checklist", new[] { "list" })]
    [InlineData("completed=true", new[] { "done" })]
    [InlineData("completed=false", new[] { "plain", "list" })]
    [InlineData("pinned=true", new string[0])]
    [InlineData("sort=oldest&status=all", new[] { "list", "plain", "done", "archived", "trashed" })]
    public async Task Filters_and_sort_orders_select_and_order_the_expected_notes(string query, string[] expected)
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await SeedAsync(world, world.Alice, "list", T0, type: NoteType.Checklist);
        await SeedAsync(world, world.Alice, "plain", T0 + Duration.FromMinutes(1));
        await SeedAsync(world, world.Alice, "done", T0 + Duration.FromMinutes(2), completed: true);
        await SeedAsync(world, world.Alice, "archived", T0 + Duration.FromMinutes(3), NoteStatus.Archived);
        await SeedAsync(world, world.Alice, "trashed", T0 + Duration.FromMinutes(4), NoteStatus.Trash);

        var (page, response) = await ListAsync(world, "?" + query);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Titles(page)); // each expected list is written in the order the request asks for
    }

    [Fact]
    public async Task The_created_range_is_half_open_and_accepts_any_RFC_3339_offset()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await SeedAsync(world, world.Alice, "before", T0 - Duration.FromSeconds(1));
        await SeedAsync(world, world.Alice, "at start", T0);
        await SeedAsync(world, world.Alice, "inside", T0 + Duration.FromHours(12));
        await SeedAsync(world, world.Alice, "at end", T0 + Duration.FromDays(1));

        var (utc, _) = await ListAsync(world, $"?createdFrom={Uri.EscapeDataString("2026-03-01T12:00:00Z")}&createdTo={Uri.EscapeDataString("2026-03-02T12:00:00Z")}&sort=oldest");
        var (offset, _) = await ListAsync(world, $"?createdFrom={Uri.EscapeDataString("2026-03-01T14:00:00+02:00")}&createdTo={Uri.EscapeDataString("2026-03-02T07:00:00-05:00")}&sort=oldest");

        Assert.Equal(["at start", "inside"], Titles(utc)); // [from, to): the start is in, the end is out
        Assert.Equal(["at start", "inside"], Titles(offset));
        var (_, backwards) = await ListAsync(world, $"?createdFrom={Uri.EscapeDataString("2026-03-02T00:00:00Z")}&createdTo={Uri.EscapeDataString("2026-03-01T00:00:00Z")}");
        await AssertProblemAsync(backwards, HttpStatusCode.UnprocessableEntity, "validation_failed");
    }

    [Theory]
    [InlineData("newest")]
    [InlineData("oldest")]
    [InlineData("manual")]
    public async Task Pages_follow_each_other_without_gaps_or_repeats_even_when_sort_keys_tie(string sort)
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var expected = new List<(Guid Id, bool Pinned, Instant Created, long Rank)>();
        for (var i = 0; i < 23; i++)
        {
            // Many notes share one creation instant and one rank, so only the ID tie-break keeps the order stable.
            var created = T0 + Duration.FromMinutes(i % 4);
            var pinned = i % 5 == 0;
            var rank = i % 3;
            var id = await SeedAsync(world, world.Alice, $"n{i}", created, pinned: pinned, rank: rank);
            expected.Add((id, pinned, created, rank));
        }

        var order = sort switch
        {
            "oldest" => expected.OrderByDescending(n => n.Pinned).ThenBy(n => n.Created).ThenBy(n => n.Id, GuidOrder),
            "manual" => expected.OrderBy(n => n.Rank).ThenBy(n => n.Id, GuidOrder),
            _ => expected.OrderByDescending(n => n.Pinned).ThenByDescending(n => n.Created).ThenByDescending(n => n.Id, GuidOrder),
        };

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var (page, response) = await ListAsync(world, $"?sort={sort}&limit=5" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 20);

        Assert.Equal(5, pages);
        Assert.Equal(seen.Distinct().Count(), seen.Count);   // no repeats
        Assert.Equal(order.Select(n => n.Id), seen);          // no gaps, in the documented total order
    }

    /// <summary>PostgreSQL compares uuids bytewise from the first byte, which is not .NET's Guid ordering.</summary>
    private static readonly IComparer<Guid> GuidOrder = Comparer<Guid>.Create((a, b) => a.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(b.ToByteArray(bigEndian: true)));

    [Fact]
    public async Task A_cursor_only_works_for_the_owner_and_filters_it_was_issued_for_and_tampering_is_400()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        for (var i = 0; i < 4; i++)
        {
            await SeedAsync(world, world.Alice, $"a{i}", T0 + Duration.FromMinutes(i));
            await SeedAsync(world, world.Bob, $"b{i}", T0 + Duration.FromMinutes(i));
        }

        var (first, _) = await ListAsync(world, "?limit=2");
        var cursor = first.GetProperty("nextCursor").GetString()!;
        var escaped = Uri.EscapeDataString(cursor);

        var (next, ok) = await ListAsync(world, $"?limit=2&cursor={escaped}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(["a1", "a0"], Titles(next));

        using var bob = world.TokenFor(world.Bob, "notes:read");
        var tampered = cursor[..^3] + (cursor[^3] == 'A' ? "B" : "A") + cursor[^2..];
        var attempts = new Dictionary<string, string>
        {
            ["another owner's cursor"] = $"?limit=2&cursor={escaped}",
            ["tampered"] = $"?limit=2&cursor={Uri.EscapeDataString(tampered)}",
            ["different filters"] = $"?limit=2&status=archived&cursor={escaped}",
            ["different sort"] = $"?limit=2&sort=oldest&cursor={escaped}",
            ["garbage"] = "?limit=2&cursor=not-a-cursor",
            ["too long"] = $"?limit=2&cursor={new string('A', 2049)}",
        };

        foreach (var (name, query) in attempts)
        {
            var (_, response) = await ListAsync(world, query, name == "another owner's cursor" ? bob : null);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request", name);
        }
    }

    [Fact]
    public async Task The_cursor_is_opaque_and_carries_no_readable_note_data()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var id = await SeedAsync(world, world.Alice, "needle title", T0, body: "needle body");
        await SeedAsync(world, world.Alice, "second", T0 + Duration.FromMinutes(1));

        var (page, _) = await ListAsync(world, "?limit=1");
        var cursor = page.GetProperty("nextCursor").GetString()!;

        Assert.DoesNotContain(id.ToString(), cursor, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(world.Alice.ToString(), cursor, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("needle", cursor, StringComparison.OrdinalIgnoreCase);
        Assert.True(cursor.Length < 2048);
    }

    [Theory]
    [InlineData("limit=0", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("limit=101", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("limit=many", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("status=everything", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("type=memo", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("sort=sideways", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("pinned=maybe", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("createdFrom=yesterday", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("q=anything", HttpStatusCode.UnprocessableEntity, "validation_failed")]        // search arrives with T09
    [InlineData("sort=relevance", HttpStatusCode.UnprocessableEntity, "validation_failed")]    // needs a query (T09)
    [InlineData("tagIds=00000000-0000-0000-0000-000000000001", HttpStatusCode.UnprocessableEntity, "validation_failed")] // tag filters arrive with T05
    public async Task Invalid_list_parameters_are_refused_not_silently_ignored(string query, HttpStatusCode status, string code)
    {
        await using var world = await NoteWorld.StartAsync(postgres);

        var (_, response) = await ListAsync(world, "?" + query);

        await AssertProblemAsync(response, status, code);
    }

    [Fact]
    public async Task The_limit_defaults_to_30_and_can_be_100()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await using (var db = world.Harness.Db())
        {
            for (var i = 0; i < 105; i++)
            {
                db.Notes.Add(new Note { Id = Guid.NewGuid(), OwnerId = world.Alice, Title = $"n{i}", Body = "b", CreatedAt = T0 + Duration.FromMinutes(i), UpdatedAt = T0 });
            }

            await db.SaveChangesAsync();
        }

        var (defaultPage, _) = await ListAsync(world);
        var (maxPage, _) = await ListAsync(world, "?limit=100");

        Assert.Equal(30, defaultPage.GetProperty("items").GetArrayLength());
        Assert.NotEqual(JsonValueKind.Null, defaultPage.GetProperty("nextCursor").ValueKind);
        Assert.Equal(100, maxPage.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Summaries_carry_a_plain_text_snippet_the_tags_and_the_counts_not_the_body()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var tag = await world.SeedTagAsync(world.Alice, "home");
        var long200 = string.Join("\n\n", Enumerable.Repeat("word", 120)); // far more than 200 characters once collapsed
        var id = await SeedAsync(world, world.Alice, "summarised", T0, body: "  first   line\n\n<b>second</b>\t<script>alert(1)</script>  " + long200);
        await using (var db = world.Harness.Db())
        {
            var now = world.Harness.Clock.GetCurrentInstant();
            db.NoteTags.Add(new NoteTag { OwnerId = world.Alice, NoteId = id, TagId = tag, CreatedAt = now });
            db.ChecklistItems.AddRange(
                new ChecklistItem { Id = Guid.NewGuid(), OwnerId = world.Alice, NoteId = id, Text = "a", Completed = true, Position = 1, CreatedAt = now, UpdatedAt = now },
                new ChecklistItem { Id = Guid.NewGuid(), OwnerId = world.Alice, NoteId = id, Text = "b", Position = 2, CreatedAt = now, UpdatedAt = now });
            db.Attachments.Add(new Attachment { Id = Guid.NewGuid(), OwnerId = world.Alice, NoteId = id, OriginalFilename = "a.txt", MediaType = "text/plain", SizeBytes = 3, Sha256 = new string('c', 64), StorageKey = "k/" + Guid.NewGuid().ToString("N"), CreatedAt = now });
            await db.SaveChangesAsync();
        }

        var (page, _) = await ListAsync(world);
        var row = page.GetProperty("items")[0];

        var snippet = row.GetProperty("snippet").GetString()!;
        Assert.StartsWith("first line <b>second</b> <script>alert(1)</script> word word", snippet); // collapsed, and text stays text
        Assert.True(snippet.Length <= 201);
        Assert.EndsWith("…", snippet);
        Assert.False(row.TryGetProperty("body", out _));
        Assert.Equal(["home"], row.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal((1, 2, 1), (row.GetProperty("attachmentCount").GetInt32(), row.GetProperty("itemCount").GetInt32(), row.GetProperty("completedItemCount").GetInt32()));
    }

    [Fact]
    public async Task New_notes_go_to_the_top_of_the_manual_order()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        await world.NewNote("first");
        world.Harness.Clock.Advance(Duration.FromMinutes(1));
        await world.NewNote("second");
        world.Harness.Clock.Advance(Duration.FromMinutes(1));
        await world.NewNote("third");

        var (page, _) = await ListAsync(world, "?sort=manual");

        Assert.Equal(["third", "second", "first"], page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("snippet").GetString()!).ToArray());
    }
}
