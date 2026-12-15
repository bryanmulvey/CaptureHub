using System.Net;
using System.Text.Json;
using CaptureHub.Domain.Notes;
using CaptureHub.Domain.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using static CaptureHub.Tests.Integration.Isolation.IsolationWorld;
using static CaptureHub.Tests.Integration.Notes.NoteWorld;

namespace CaptureHub.Tests.Integration.Notes;

/// <summary>T04: archive, trash, restore and permanent deletion, retention, and idempotent retries (spec 05 lifecycle).</summary>
[Collection(PostgresCollection.Name)]
public sealed class NoteLifecycleTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Archiving_a_pinned_note_clears_the_pin_and_restoring_returns_it_active_and_unpinned()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("pinned thought", pinned: true);
        Assert.True((await world.RowAsync(id)).Pinned);

        var archived = await world.Action("archive", id, Tag(v1));
        var archivedJson = await JsonOf(archived);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal("archived", archivedJson.GetProperty("status").GetString());
        Assert.False(archivedJson.GetProperty("pinned").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, archivedJson.GetProperty("archivedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, archivedJson.GetProperty("trashedAt").ValueKind);
        Assert.Equal("\"2\"", Etag(archived));

        var restored = await world.Action("restore", id, Etag(archived));
        var restoredJson = await JsonOf(restored);
        Assert.Equal("active", restoredJson.GetProperty("status").GetString());
        Assert.False(restoredJson.GetProperty("pinned").GetBoolean()); // restoring never brings the pin back
        Assert.Equal(JsonValueKind.Null, restoredJson.GetProperty("archivedAt").ValueKind);
        Assert.Equal(3, restoredJson.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task The_lifecycle_allows_only_its_own_transitions_and_refuses_the_rest_with_409()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("moving");

        await AssertProblemAsync(await world.Action("restore", id, Tag(v1)), HttpStatusCode.Conflict, "conflict"); // active cannot be restored

        var archived = await world.Action("archive", id, Tag(v1));
        await AssertProblemAsync(await world.Action("archive", id, Etag(archived)), HttpStatusCode.Conflict, "conflict"); // already archived

        var trashed = await world.Action("trash", id, Etag(archived)); // archived → trash is allowed
        Assert.Equal("trash", (await JsonOf(trashed)).GetProperty("status").GetString());
        await AssertProblemAsync(await world.Action("trash", id, Etag(trashed)), HttpStatusCode.Conflict, "conflict");
        await AssertProblemAsync(await world.Action("archive", id, Etag(trashed)), HttpStatusCode.Conflict, "conflict"); // trash → archive is not a transition

        var row = await world.RowAsync(id);
        Assert.Equal(NoteStatus.Trash, row.Status);
        Assert.NotNull(row.TrashedAt);
        Assert.Null(row.ArchivedAt); // status and timestamps always agree
        Assert.Equal(3, row.Version); // refused transitions changed nothing
    }

    [Fact]
    public async Task A_note_in_the_trash_is_read_only_until_it_is_restored_but_an_archived_one_can_still_be_edited()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("original");

        var archived = await world.Action("archive", id, Tag(v1));
        var editedWhileArchived = await world.Patch(id, "{\"body\":\"edited in the archive\"}", Etag(archived));
        Assert.Equal(HttpStatusCode.OK, editedWhileArchived.StatusCode);
        await AssertProblemAsync(await world.Patch(id, "{\"pinned\":true}", Etag(editedWhileArchived)), HttpStatusCode.Conflict, "conflict"); // only active notes can be pinned

        var trashed = await world.Action("trash", id, Etag(editedWhileArchived));
        await AssertProblemAsync(await world.Patch(id, "{\"body\":\"nope\"}", Etag(trashed)), HttpStatusCode.Conflict, "conflict");

        var restored = await world.Action("restore", id, Etag(trashed));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var editedAgain = await world.Patch(id, "{\"body\":\"back\",\"pinned\":true}", Etag(restored));
        Assert.True((await JsonOf(editedAgain)).GetProperty("pinned").GetBoolean());
    }

    [Fact]
    public async Task Trashing_needs_the_delete_scope_and_the_other_transitions_only_the_write_scope()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("scoped");
        using var writer = world.TokenFor(world.Alice, "notes:read", "notes:write");

        await AssertProblemAsync(await world.Action("trash", id, Tag(v1), client: writer), HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Equal("active", (await world.RowAsync(id)).Status);

        var archived = await world.Action("archive", id, Tag(v1), client: writer);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Action("restore", id, Etag(archived), client: writer)).StatusCode);
    }

    [Fact]
    public async Task Purging_removes_only_a_trashed_note_with_everything_it_owns_and_keeps_the_capture_ledger()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("to be purged");
        var (other, _) = await world.NewNote("bystander");
        var tag = await world.SeedTagAsync(world.Alice, "keepme");
        var mutationId = Guid.NewGuid();
        await using (var db = world.Harness.Db())
        {
            var now = world.Harness.Clock.GetCurrentInstant();
            db.NoteTags.Add(new NoteTag { OwnerId = world.Alice, NoteId = id, TagId = tag, CreatedAt = now });
            db.ChecklistItems.Add(new ChecklistItem { Id = Guid.NewGuid(), OwnerId = world.Alice, NoteId = id, Text = "item", CreatedAt = now, UpdatedAt = now });
            db.Attachments.Add(new Attachment
            {
                Id = Guid.NewGuid(),
                OwnerId = world.Alice,
                NoteId = id,
                OriginalFilename = "f.txt",
                MediaType = "text/plain",
                SizeBytes = 1,
                Sha256 = new string('a', 64),
                StorageKey = "k/" + Guid.NewGuid().ToString("N"),
                CreatedAt = now,
            });
            db.CaptureLedger.Add(new CaptureLedgerEntry { OwnerId = world.Alice, ClientMutationId = mutationId, Fingerprint = new string('b', 64), Result = "{\"noteId\":\"" + id + "\"}", CreatedAt = now });
            await db.SaveChangesAsync();
        }

        // Not in the trash: refused, whatever the status.
        await AssertProblemAsync(await world.PurgeAsBrowser(id, Tag(v1)), HttpStatusCode.Conflict, "conflict");
        var archived = await world.Action("archive", id, Tag(v1));
        await AssertProblemAsync(await world.PurgeAsBrowser(id, Etag(archived)), HttpStatusCode.Conflict, "conflict");
        var trashed = await world.Action("trash", id, Etag(archived));

        await AssertProblemAsync(await world.PurgeAsBrowser(id, null), HttpStatusCode.PreconditionRequired, "precondition_required");
        await AssertProblemAsync(await world.PurgeAsBrowser(id, "\"1\""), HttpStatusCode.PreconditionFailed, "precondition_failed");
        Assert.NotNull(await world.RowAsyncOrNull(id));

        var purged = await world.PurgeAsBrowser(id, Etag(trashed));
        Assert.Equal(HttpStatusCode.NoContent, purged.StatusCode);

        await using var after = world.Harness.Db();
        Assert.Null(await world.RowAsyncOrNull(id));
        Assert.Equal(0, await after.NoteTags.IgnoreQueryFilters().CountAsync(x => x.NoteId == id));
        Assert.Equal(0, await after.ChecklistItems.IgnoreQueryFilters().CountAsync(x => x.NoteId == id));
        Assert.Equal(0, await after.Attachments.IgnoreQueryFilters().CountAsync(x => x.NoteId == id));
        Assert.Equal(1, await after.Tags.IgnoreQueryFilters().CountAsync(t => t.Id == tag)); // the tag itself stays
        Assert.NotNull(await world.RowAsyncOrNull(other));                                    // other notes are untouched
        Assert.Equal(1, await after.CaptureLedger.IgnoreQueryFilters().CountAsync(e => e.ClientMutationId == mutationId)); // the ledger outlives the note
        Assert.Equal(1, await after.AuditEvents.IgnoreQueryFilters().CountAsync(e => e.Action == "note_purged" && e.OwnerId == world.Alice));

        await AssertProblemAsync(await world.Get(id), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Purging_is_for_signed_in_browsers_only_never_for_a_token()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("trash me");
        var trashed = await world.Action("trash", id, Tag(v1));

        var request = Json(HttpMethod.Delete, $"{Base}/notes/{id}", null, Etag(trashed));
        await AssertProblemAsync(await world.Script.SendAsync(request), HttpStatusCode.Forbidden, "credential_not_allowed");

        Assert.NotNull(await world.RowAsyncOrNull(id));
    }

    // ---- retention ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Retention_purges_notes_trashed_for_30_days_for_every_owner_and_nothing_else()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        using var bob = world.TokenFor(world.Bob, "notes:read", "notes:write", "notes:delete");

        var (aliceOld, av) = await world.NewNote("alice old");
        var (aliceArchived, avv) = await world.NewNote("alice archived");
        var (aliceActive, _) = await world.NewNote("alice active");
        var bobOldId = (await JsonOf(await world.Create("{\"body\":\"bob old\"}", client: bob))).GetProperty("id").GetGuid();
        await world.Action("trash", aliceOld, Tag(av));
        await world.Action("archive", aliceArchived, Tag(avv));
        await world.Action("trash", bobOldId, Tag(1), client: bob);

        world.Harness.Clock.Advance(Duration.FromDays(29) + Duration.FromHours(23));
        var (aliceRecent, rv) = await world.NewNote("alice recent");
        await world.Action("trash", aliceRecent, Tag(rv)); // trashed just now, so it has 30 days to go

        await using var scope = world.Harness.Host.Services.CreateAsyncScope();
        var retention = scope.ServiceProvider.GetRequiredService<CaptureHub.Application.Notes.ITrashRetention>();
        Assert.Equal(0, await retention.PurgeExpiredAsync(100, CancellationToken.None)); // 29 days 23 hours: not yet

        world.Harness.Clock.Advance(Duration.FromHours(1));
        Assert.Equal(2, await retention.PurgeExpiredAsync(100, CancellationToken.None)); // the two that reached 30 days, one per owner

        Assert.Null(await world.RowAsyncOrNull(aliceOld));
        Assert.Null(await world.RowAsyncOrNull(bobOldId));
        Assert.NotNull(await world.RowAsyncOrNull(aliceArchived)); // old archive, never trashed
        Assert.NotNull(await world.RowAsyncOrNull(aliceActive));
        Assert.NotNull(await world.RowAsyncOrNull(aliceRecent));   // still has most of its retention left

        await using var db = world.Harness.Db();
        Assert.Equal(2, await db.AuditEvents.IgnoreQueryFilters().CountAsync(e => e.Action == "note_purged_by_retention"));
        Assert.Equal(0, await retention.PurgeExpiredAsync(100, CancellationToken.None)); // a second run finds nothing
    }

    [Fact]
    public async Task Retention_follows_the_configured_number_of_days()
    {
        await using var world = await NoteWorld.StartAsync(postgres, services =>
        {
            services.RemoveAll<CaptureHub.Application.Notes.TrashRetentionOptions>();
            services.AddSingleton(new CaptureHub.Application.Notes.TrashRetentionOptions(7)); // TRASH_RETENTION_DAYS=7
        });
        var (id, version) = await world.NewNote("short retention");
        await world.Action("trash", id, Tag(version));
        await using var scope = world.Harness.Host.Services.CreateAsyncScope();
        var retention = scope.ServiceProvider.GetRequiredService<CaptureHub.Application.Notes.ITrashRetention>();

        world.Harness.Clock.Advance(Duration.FromDays(7) - Duration.FromSeconds(1));
        Assert.Equal(0, await retention.PurgeExpiredAsync(10, CancellationToken.None));
        world.Harness.Clock.Advance(Duration.FromSeconds(1));
        Assert.Equal(1, await retention.PurgeExpiredAsync(10, CancellationToken.None));
        Assert.Null(await world.RowAsyncOrNull(id));
    }

    [Fact]
    public async Task Retention_is_bounded_per_run_and_a_restored_note_is_never_purged()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var (id, version) = await world.NewNote($"n{i}");
            ids.Add(id);
            await world.Action("trash", id, Tag(version));
        }

        var rescued = ids[0];
        var restored = await world.Action("restore", rescued, Tag(2));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        world.Harness.Clock.Advance(Duration.FromDays(31));
        await using var scope = world.Harness.Host.Services.CreateAsyncScope();
        var retention = scope.ServiceProvider.GetRequiredService<CaptureHub.Application.Notes.ITrashRetention>();

        Assert.Equal(3, await retention.PurgeExpiredAsync(3, CancellationToken.None));   // the batch size bounds one run
        Assert.Equal(1, await retention.PurgeExpiredAsync(3, CancellationToken.None));   // the rest, minus the restored note
        Assert.NotNull(await world.RowAsyncOrNull(rescued));
        Assert.Equal("active", (await world.RowAsync(rescued)).Status);
    }

    // ---- idempotency -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_retried_create_with_the_same_key_returns_the_original_201_and_creates_one_note()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        const string json = "{\"body\":\"submitted once\",\"title\":\"Once\"}";

        var first = await world.Create(json, key: "create-1");
        var retry = await world.Create(json, key: "create-1");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync()); // byte for byte
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        await using var db = world.Harness.Db();
        Assert.Equal(1, await db.Notes.IgnoreQueryFilters().CountAsync(n => n.Title == "Once"));
    }

    [Fact]
    public async Task A_retried_lifecycle_change_with_the_same_key_is_applied_once_even_though_its_precondition_is_now_stale()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("retry me");

        var first = await world.Action("archive", id, Tag(v1), key: "archive-1");
        var retry = await world.Action("archive", id, Tag(v1), key: "archive-1"); // the client never saw the first answer
        var withoutKey = await world.Action("archive", id, Tag(v1));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
        Assert.Equal("\"2\"", Etag(retry)); // the ETag that went with the original response
        await AssertProblemAsync(withoutKey, HttpStatusCode.PreconditionFailed, "precondition_failed");
        Assert.Equal(2, (await world.RowAsync(id)).Version);
    }

    [Fact]
    public async Task A_key_reused_for_a_different_patch_is_409_and_the_second_patch_is_not_applied()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("original");

        var first = await world.Patch(id, "{\"body\":\"one\"}", Tag(v1), key: "patch-key");
        var reordered = await world.Patch(id, "{ \"body\": \"one\" }", Tag(v1), key: "patch-key"); // same request, other whitespace
        var different = await world.Patch(id, "{\"body\":\"two\"}", Etag(first), key: "patch-key");

        Assert.Equal(await first.Content.ReadAsStringAsync(), await reordered.Content.ReadAsStringAsync());
        await AssertProblemAsync(different, HttpStatusCode.Conflict, "idempotency_key_reused");
        Assert.Equal("one", (await world.RowAsync(id)).Body);
    }

    [Fact]
    public async Task Concurrent_lifecycle_requests_with_one_key_apply_once_and_all_answer_alike()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("racing archive");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => world.Action("archive", id, Tag(v1), key: "race-archive")));

        var bodies = new List<string>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.Single(bodies.Distinct());
        Assert.Equal(2, (await world.RowAsync(id)).Version);
    }

    [Fact]
    public async Task Concurrent_lifecycle_requests_without_a_key_let_exactly_one_win()
    {
        await using var world = await NoteWorld.StartAsync(postgres);
        var (id, v1) = await world.NewNote("racing");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => world.Action("trash", id, Tag(v1))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.PreconditionFailed, r.StatusCode));
        Assert.Equal(2, (await world.RowAsync(id)).Version);
    }
}
