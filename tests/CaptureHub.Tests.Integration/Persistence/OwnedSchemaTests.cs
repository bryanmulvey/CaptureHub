using CaptureHub.Domain.Notes;
using CaptureHub.Domain.Preferences;
using CaptureHub.Domain.Security;
using CaptureHub.Infrastructure.Identity;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NodaTime;

namespace CaptureHub.Tests.Integration.Persistence;

/// <summary>
/// T03: the schema itself makes cross-owner data impossible and rejects invalid values, whatever the application does
/// (spec 04: owner_id everywhere, composite foreign keys, check constraints, optimistic-concurrency versions).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OwnedSchemaTests(PostgresFixture postgres)
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 14, 9, 0);

    private static readonly string[] IdentityTables =
    [
        "AspNetUsers", "AspNetRoles", "AspNetUserRoles", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserTokens", "AspNetRoleClaims",
    ];

    private static async Task<Guid> AddOwnerAsync(AppDbContext db, string name)
    {
        var owner = new OwnerUser { Id = Guid.NewGuid(), UserName = name, NormalizedUserName = name.ToUpperInvariant() };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        return owner.Id;
    }

    private static Note NewNote(Guid owner, string title = "n") => new() { Id = Guid.NewGuid(), OwnerId = owner, Title = title, CreatedAt = Now, UpdatedAt = Now };

    private static Tag NewTag(Guid owner, string name = "work", Guid? parent = null) =>
        new() { Id = Guid.NewGuid(), OwnerId = owner, Name = name, NormalizedName = name.ToLowerInvariant(), ParentId = parent, CreatedAt = Now, UpdatedAt = Now };

    private static async Task<PostgresException> ViolationOf(Func<Task> action)
    {
        var failure = await Assert.ThrowsAsync<DbUpdateException>(action);
        return Assert.IsType<PostgresException>(failure.InnerException);
    }

    private async Task<(string Connection, Guid Alice, Guid Bob)> TwoOwnersAsync()
    {
        var connection = await postgres.CreateMigratedDatabaseAsync();
        await using var db = PostgresFixture.NewContext(connection);
        return (connection, await AddOwnerAsync(db, "alice"), await AddOwnerAsync(db, "bob"));
    }

    [Fact]
    public async Task Every_table_that_holds_owner_data_has_a_mandatory_owner_id_with_a_foreign_key_to_the_owner()
    {
        var connection = await postgres.CreateMigratedDatabaseAsync();
        await using var data = new NpgsqlConnection(connection);
        await data.OpenAsync();

        var tables = await ReadColumnAsync(data, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'");
        var nullable = (await ReadPairsAsync(data, "SELECT table_name, is_nullable FROM information_schema.columns WHERE table_schema = 'public' AND column_name = 'owner_id'"))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var ownerFks = (await ReadColumnAsync(data, """
            SELECT c.conrelid::regclass::text
            FROM pg_constraint c
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = c.conkey[1]
            WHERE c.contype = 'f' AND c.confrelid = '"AspNetUsers"'::regclass AND cardinality(c.conkey) = 1 AND a.attname = 'owner_id'
            """)).ToHashSet(StringComparer.Ordinal);

        // Every table that is not Identity plumbing or migration bookkeeping must be owner-scoped. A table added later is
        // checked automatically: it fails this test until it carries a mandatory owner_id and a foreign key.
        var ownerData = tables.Where(t => !IdentityTables.Contains(t, StringComparer.Ordinal) && t != "__ef_migrations_history").ToList();
        foreach (var required in new[] { "notes", "tags", "note_tags", "checklist_items", "attachments", "user_preferences", "capture_ledger", "idempotency_records", "api_tokens", "owner_sessions", "audit_events" })
        {
            Assert.Contains(required, ownerData);
        }

        foreach (var table in ownerData)
        {
            Assert.True(nullable.ContainsKey(table), $"{table} has no owner_id column.");
            // The audit trail keeps events that have no owner (a failed login for an unknown name); every other table is mandatory.
            Assert.Equal(table == "audit_events" ? "YES" : "NO", nullable[table]);
            Assert.True(ownerFks.Contains(table), $"{table}.owner_id has no foreign key to the owners table.");
        }
    }

    [Fact]
    public async Task A_row_cannot_reference_a_note_or_tag_of_another_owner()
    {
        var (connection, alice, bob) = await TwoOwnersAsync();
        await using var db = PostgresFixture.NewContext(connection);
        var aliceNote = NewNote(alice);
        var bobTag = NewTag(bob);
        var aliceTag = NewTag(alice, "mine");
        var aliceChild = NewTag(alice, "child", parent: aliceTag.Id);
        db.AddRange(aliceNote, bobTag, aliceTag);
        await db.SaveChangesAsync();
        db.Add(aliceChild);
        db.NoteTags.Add(new NoteTag { OwnerId = alice, NoteId = aliceNote.Id, TagId = aliceTag.Id, CreatedAt = Now });
        await db.SaveChangesAsync(); // control: same-owner references are fine
        db.ChangeTracker.Clear();

        async Task<string?> Constraint(Action<AppDbContext> stage)
        {
            await using var attempt = PostgresFixture.NewContext(connection);
            stage(attempt);
            var violation = await ViolationOf(() => attempt.SaveChangesAsync());
            Assert.Equal("23503", violation.SqlState);
            return violation.ConstraintName;
        }

        // Alice's note tagged with Bob's tag (owner column says Alice, tag is Bob's).
        Assert.Equal("fk_note_tags_tags_owner_id_tag_id", await Constraint(c => c.NoteTags.Add(new NoteTag { OwnerId = alice, NoteId = aliceNote.Id, TagId = bobTag.Id, CreatedAt = Now })));
        // Bob claiming Alice's note.
        Assert.Equal("fk_note_tags_notes_owner_id_note_id", await Constraint(c => c.NoteTags.Add(new NoteTag { OwnerId = bob, NoteId = aliceNote.Id, TagId = bobTag.Id, CreatedAt = Now })));
        Assert.Equal("fk_checklist_items_notes_owner_id_note_id", await Constraint(c => c.ChecklistItems.Add(new ChecklistItem { Id = Guid.NewGuid(), OwnerId = bob, NoteId = aliceNote.Id, Text = "x", CreatedAt = Now, UpdatedAt = Now })));
        Assert.Equal("fk_attachments_notes_owner_id_note_id", await Constraint(c => c.Attachments.Add(new Attachment
        {
            Id = Guid.NewGuid(), OwnerId = bob, NoteId = aliceNote.Id, OriginalFilename = "a", MediaType = "text/plain", SizeBytes = 1, Sha256 = new string('a', 64), StorageKey = "k" + Guid.NewGuid(), CreatedAt = Now,
        })));
        // A tag hierarchy cannot cross owners either.
        Assert.Equal("fk_tags_tags_owner_id_parent_id", await Constraint(c => c.Tags.Add(NewTag(bob, "orphan", parent: aliceTag.Id))));
    }

    public static TheoryData<string> InvalidValues() => new()
    {
        "ck_notes_status", "ck_notes_type", "ck_notes_source", "ck_notes_version", "ck_tags_color", "ck_tags_name_length_empty",
        "ck_tags_name_length_long", "ck_tags_version", "ck_checklist_items_text_length_empty", "ck_checklist_items_text_length_long",
        "ck_attachments_sha256", "ck_attachments_size", "ck_user_preferences_theme", "ck_user_preferences_default_view",
        "ck_user_preferences_week_start", "ck_user_preferences_font_scale", "ck_user_preferences_clock_format", "ck_api_tokens_hash_length",
        "ck_idempotency_records_fingerprint", "ck_capture_ledger_fingerprint", "ck_note_tags_origin",
    };

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public async Task The_database_rejects_invalid_values(string scenario)
    {
        var (connection, alice, _) = await TwoOwnersAsync();
        await using var db = PostgresFixture.NewContext(connection);
        var note = NewNote(alice);
        db.Notes.Add(note);
        await db.SaveChangesAsync();
        var preferencesOwner = alice;

        switch (scenario)
        {
            case "ck_notes_status": db.Notes.Add(NewNote(alice).Tweak(n => n.Status = "deleted")); break;
            case "ck_notes_type": db.Notes.Add(NewNote(alice).Tweak(n => n.Type = "memo")); break;
            case "ck_notes_source": db.Notes.Add(NewNote(alice).Tweak(n => n.Source = "fax")); break;
            case "ck_notes_version": db.Notes.Add(NewNote(alice).Tweak(n => n.Version = 0)); break;
            case "ck_tags_color": db.Tags.Add(NewTag(alice).Tweak(t => t.Color = "red")); break;
            case "ck_tags_name_length_empty": db.Tags.Add(NewTag(alice, "x").Tweak(t => t.Name = string.Empty)); break;
            case "ck_tags_name_length_long": db.Tags.Add(NewTag(alice, "x").Tweak(t => t.Name = new string('n', 65))); break;
            case "ck_tags_version": db.Tags.Add(NewTag(alice).Tweak(t => t.Version = 0)); break;
            case "ck_checklist_items_text_length_empty": db.ChecklistItems.Add(NewItem(alice, note.Id, string.Empty)); break;
            case "ck_checklist_items_text_length_long": db.ChecklistItems.Add(NewItem(alice, note.Id, new string('t', 1001))); break;
            case "ck_attachments_sha256": db.Attachments.Add(NewAttachment(alice, note.Id).Tweak(a => a.Sha256 = "not-hex")); break;
            case "ck_attachments_size": db.Attachments.Add(NewAttachment(alice, note.Id).Tweak(a => a.SizeBytes = 0)); break;
            case "ck_user_preferences_theme": db.Preferences.Add(new UserPreferences { OwnerId = preferencesOwner, Theme = "neon", UpdatedAt = Now }); break;
            case "ck_user_preferences_default_view": db.Preferences.Add(new UserPreferences { OwnerId = preferencesOwner, DefaultView = "cube", UpdatedAt = Now }); break;
            case "ck_user_preferences_week_start": db.Preferences.Add(new UserPreferences { OwnerId = preferencesOwner, WeekStart = "friday", UpdatedAt = Now }); break;
            case "ck_user_preferences_font_scale": db.Preferences.Add(new UserPreferences { OwnerId = preferencesOwner, FontScale = "huge", UpdatedAt = Now }); break;
            case "ck_user_preferences_clock_format": db.Preferences.Add(new UserPreferences { OwnerId = preferencesOwner, ClockFormat = "36h", UpdatedAt = Now }); break;
            case "ck_api_tokens_hash_length":
                db.ApiTokens.Add(new ApiToken { Id = Guid.NewGuid(), OwnerId = alice, Name = "t", Prefix = "abcdef12", Hash = [1, 2, 3], Scopes = [], CreatedAt = Now });
                break;
            case "ck_idempotency_records_fingerprint":
                db.IdempotencyRecords.Add(new IdempotencyRecord { OwnerId = alice, Method = "POST", Route = "/r", Key = "k", Fingerprint = "short", CreatedAt = Now, ExpiresAt = Now });
                break;
            case "ck_capture_ledger_fingerprint":
                db.CaptureLedger.Add(new CaptureLedgerEntry { OwnerId = alice, ClientMutationId = Guid.NewGuid(), Fingerprint = "short", CreatedAt = Now });
                break;
            case "ck_note_tags_origin":
                var tag = NewTag(alice);
                db.Tags.Add(tag);
                await db.SaveChangesAsync();
                db.NoteTags.Add(new NoteTag { OwnerId = alice, NoteId = note.Id, TagId = tag.Id, Origin = "telepathy", CreatedAt = Now });
                break;
            default:
                throw new InvalidOperationException(scenario);
        }

        var violation = await ViolationOf(() => db.SaveChangesAsync());

        if (scenario.EndsWith("_long", StringComparison.Ordinal))
        {
            // Over-long text never reaches the check constraint: the column type (varchar(n)) refuses it first.
            Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, violation.SqlState);
            return;
        }

        Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
        Assert.StartsWith(scenario.Replace("_empty", string.Empty, StringComparison.Ordinal), violation.ConstraintName, StringComparison.Ordinal);
    }

    private static ChecklistItem NewItem(Guid owner, Guid note, string text) =>
        new() { Id = Guid.NewGuid(), OwnerId = owner, NoteId = note, Text = text, CreatedAt = Now, UpdatedAt = Now };

    private static Attachment NewAttachment(Guid owner, Guid note) => new()
    {
        Id = Guid.NewGuid(), OwnerId = owner, NoteId = note, OriginalFilename = "a.txt", MediaType = "text/plain", SizeBytes = 5, Sha256 = new string('b', 64), StorageKey = "k" + Guid.NewGuid(), CreatedAt = Now,
    };

    [Fact]
    public async Task Sibling_tag_names_are_unique_per_owner_and_parent_including_the_root_level()
    {
        var (connection, alice, bob) = await TwoOwnersAsync();
        await using var db = PostgresFixture.NewContext(connection);
        var parentA = NewTag(alice, "parent-a");
        var parentB = NewTag(alice, "parent-b");
        db.AddRange(parentA, parentB, NewTag(alice, "work"));
        await db.SaveChangesAsync();

        // The same name under a different parent, and the same root name for another owner, are fine.
        db.AddRange(NewTag(alice, "work", parentA.Id), NewTag(alice, "work", parentB.Id), NewTag(bob, "work"));
        await db.SaveChangesAsync();

        // A duplicate root name (NULL parent) is refused, case-insensitively through the normalized name.
        await using var dupRoot = PostgresFixture.NewContext(connection);
        dupRoot.Tags.Add(NewTag(alice, "Work").Tweak(t => t.NormalizedName = "work"));
        var rootViolation = await ViolationOf(() => dupRoot.SaveChangesAsync());
        Assert.Equal("23505", rootViolation.SqlState);
        Assert.Equal("ux_tags_owner_parent_name", rootViolation.ConstraintName);

        await using var dupChild = PostgresFixture.NewContext(connection);
        dupChild.Tags.Add(NewTag(alice, "work", parentA.Id));
        Assert.Equal("23505", (await ViolationOf(() => dupChild.SaveChangesAsync())).SqlState);
    }

    [Fact]
    public async Task Deleting_a_note_removes_its_parts_and_deleting_a_tag_removes_only_its_links()
    {
        var (connection, alice, _) = await TwoOwnersAsync();
        await using (var db = PostgresFixture.NewContext(connection))
        {
            await SeedData_For(db, alice);
        }

        await using (var db = PostgresFixture.NewContext(connection))
        {
            await db.Tags.IgnoreQueryFilters().ExecuteDeleteAsync();
            Assert.Equal(0, await db.NoteTags.IgnoreQueryFilters().CountAsync());
            Assert.Equal(1, await db.Notes.IgnoreQueryFilters().CountAsync()); // the note itself survives its tag
            Assert.Equal(1, await db.ChecklistItems.IgnoreQueryFilters().CountAsync());

            await db.Notes.IgnoreQueryFilters().ExecuteDeleteAsync();
            Assert.Equal(0, await db.ChecklistItems.IgnoreQueryFilters().CountAsync());
            Assert.Equal(0, await db.Attachments.IgnoreQueryFilters().CountAsync());
        }
    }

    private static async Task SeedData_For(AppDbContext db, Guid owner)
    {
        var seed = await Support.SeedData.SeedAsync(db, owner, "alice", Now);
        Assert.NotEqual(Guid.Empty, seed.NoteId);
    }

    [Fact]
    public async Task An_owner_with_data_cannot_be_deleted_by_accident()
    {
        var (connection, alice, _) = await TwoOwnersAsync();
        await using var db = PostgresFixture.NewContext(connection);
        db.Notes.Add(NewNote(alice));
        await db.SaveChangesAsync();

        var violation = await Assert.ThrowsAsync<PostgresException>(() => db.Users.Where(u => u.Id == alice).ExecuteDeleteAsync());

        Assert.Equal("23503", violation.SqlState); // owner deletion is an explicit admin procedure, never a blind cascade
    }

    [Fact]
    public async Task Two_writers_of_the_same_note_cannot_both_win()
    {
        var (connection, alice, _) = await TwoOwnersAsync();
        var note = NewNote(alice);
        await using (var seed = PostgresFixture.NewContext(connection))
        {
            seed.Notes.Add(note);
            await seed.SaveChangesAsync();
        }

        await using var first = PostgresFixture.NewContextFor(connection, alice);
        await using var second = PostgresFixture.NewContextFor(connection, alice);
        var a = await first.Notes.SingleAsync();
        var b = await second.Notes.SingleAsync();
        a.Body = "from the first writer";
        a.Version++;
        b.Body = "from the second writer";
        b.Version++;

        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = PostgresFixture.NewContextFor(connection, alice);
        Assert.Equal("from the first writer", (await check.Notes.SingleAsync()).Body);
    }

    [Fact]
    public async Task The_model_has_no_changes_missing_from_the_migrations()
    {
        var connection = await postgres.CreateMigratedDatabaseAsync();
        await using var db = PostgresFixture.NewContext(connection);

        Assert.False(db.Database.HasPendingModelChanges(), "The model differs from the migrations: add a migration for the change.");
    }

    [Fact]
    public async Task Migrating_from_the_previous_schema_keeps_existing_owners_and_sessions()
    {
        var connection = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.NewContext(connection);
        var previous = db.Database.GetMigrations().Single(m => m.EndsWith("_AddOwnerSessions", StringComparison.Ordinal));
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(previous); // the schema as T02 shipped it
        var owner = new OwnerUser { Id = Guid.NewGuid(), UserName = "alice", NormalizedUserName = "ALICE" };
        db.Users.Add(owner);
        var session = new OwnerSession { Id = Guid.NewGuid(), OwnerId = owner.Id, CreatedAt = Now, LastSeenAt = Now, IdleExpiresAt = Now + Duration.FromHours(12), AbsoluteExpiresAt = Now + Duration.FromDays(7) };
        db.OwnerSessions.Add(session);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(); // forward to the current schema

        Assert.Equal("alice", (await db.Users.SingleAsync()).UserName);
        Assert.Equal(session.Id, (await db.OwnerSessions.SingleAsync()).Id);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await db.Notes.IgnoreQueryFilters().CountAsync());
        db.Notes.Add(NewNote(owner.Id));
        await db.SaveChangesAsync(); // the new tables accept data for the pre-existing owner
    }

    [Fact]
    public async Task Owner_filters_cover_every_owned_entity_and_only_the_current_owner_is_visible()
    {
        var (connection, alice, bob) = await TwoOwnersAsync();
        await using (var db = PostgresFixture.NewContext(connection))
        {
            await Support.SeedData.SeedAsync(db, alice, "alice", Now);
            await Support.SeedData.SeedAsync(db, bob, "bob", Now);
            db.Preferences.AddRange(new UserPreferences { OwnerId = alice, UpdatedAt = Now }, new UserPreferences { OwnerId = bob, UpdatedAt = Now });
            await db.SaveChangesAsync();
        }

        await using var asAlice = PostgresFixture.NewContextFor(connection, alice);
        await using var asBob = PostgresFixture.NewContextFor(connection, bob);
        await using var nobody = PostgresFixture.NewContext(connection);

        // Every owned entity type carries the filter, so a table added later cannot forget it.
        var unfiltered = asAlice.Model.GetEntityTypes()
            .Where(e => typeof(CaptureHub.Domain.IOwnedEntity).IsAssignableFrom(e.ClrType) || e.ClrType == typeof(AuditEvent))
            .Where(e => e.GetDeclaredQueryFilters().Count == 0)
            .Select(e => e.ClrType.Name);
        Assert.Empty(unfiltered);

        Assert.Equal(["PRIVATE-ALICE title"], await asAlice.Notes.Select(n => n.Title).ToListAsync());
        Assert.Equal(["PRIVATE-BOB title"], await asBob.Notes.Select(n => n.Title).ToListAsync());
        Assert.Single(await asAlice.Tags.ToListAsync());
        Assert.Single(await asAlice.ChecklistItems.ToListAsync());
        Assert.Single(await asAlice.Attachments.ToListAsync());
        Assert.Single(await asAlice.NoteTags.ToListAsync());
        Assert.Equal(alice, (await asAlice.Preferences.SingleAsync()).OwnerId);
        Assert.Equal(bob, (await asBob.Preferences.SingleAsync()).OwnerId);

        // No owner set: owned rows are invisible rather than visible to everyone.
        Assert.Empty(await nobody.Notes.ToListAsync());
        Assert.Empty(await nobody.Tags.ToListAsync());
        Assert.Empty(await nobody.ChecklistItems.ToListAsync());
        Assert.Empty(await nobody.Attachments.ToListAsync());
        Assert.Empty(await nobody.NoteTags.ToListAsync());
        Assert.Empty(await nobody.Preferences.ToListAsync());

        // Looking another owner's row up by its exact ID still finds nothing.
        var bobNoteId = (await nobody.Notes.IgnoreQueryFilters().SingleAsync(n => n.OwnerId == bob)).Id;
        Assert.Null(await asAlice.Notes.FirstOrDefaultAsync(n => n.Id == bobNoteId));
        Assert.Null(await asAlice.Notes.FindAsync(bobNoteId));
        Assert.Equal(2, await nobody.Notes.IgnoreQueryFilters().CountAsync()); // the explicit opt-out sees both
    }

    private static async Task<List<string>> ReadColumnAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static async Task<List<KeyValuePair<string, string>>> ReadPairsAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<KeyValuePair<string, string>>();
        while (await reader.ReadAsync())
        {
            values.Add(new(reader.GetString(0), reader.GetString(1)));
        }

        return values;
    }
}

internal static class EntityTweaks
{
    /// <summary>Applies a change to a freshly built entity and returns it, so test setup reads as one expression.</summary>
    public static T Tweak<T>(this T entity, Action<T> change)
    {
        change(entity);
        return entity;
    }
}
