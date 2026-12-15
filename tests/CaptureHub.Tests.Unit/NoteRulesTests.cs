using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Application.Notes;
using CaptureHub.Domain.Notes;
using CaptureHub.Host.Notes;
using Microsoft.AspNetCore.Http;
using NodaTime;

namespace CaptureHub.Tests.Unit;

/// <summary>T04 rules that need no database: the note lifecycle state machine and the text rules.</summary>
public sealed class NoteLifecycleTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 5, 1, 9, 0);
    private static readonly Instant Later = Now + Duration.FromMinutes(5);

    private static Note NoteIn(string status, bool pinned = false) => new()
    {
        Id = Guid.NewGuid(),
        Status = status,
        Pinned = pinned,
        Version = 4,
        CreatedAt = Now,
        UpdatedAt = Now,
        ArchivedAt = status == NoteStatus.Archived ? Now : null,
        TrashedAt = status == NoteStatus.Trash ? Now : null,
    };

    [Theory]
    [InlineData(NoteStatus.Active, true, true, false, false, true, true)]
    [InlineData(NoteStatus.Archived, false, true, true, false, false, true)]
    [InlineData(NoteStatus.Trash, false, false, true, true, false, false)]
    public void Each_status_allows_exactly_its_own_transitions(string status, bool archive, bool trash, bool restore, bool purge, bool pin, bool edit)
    {
        Assert.Equal(archive, NoteLifecycle.CanArchive(status));
        Assert.Equal(trash, NoteLifecycle.CanTrash(status));
        Assert.Equal(restore, NoteLifecycle.CanRestore(status));
        Assert.Equal(purge, NoteLifecycle.CanPurge(status));
        Assert.Equal(pin, NoteLifecycle.CanPin(status));
        Assert.Equal(edit, NoteLifecycle.CanEdit(status));
    }

    [Fact]
    public void Archiving_clears_the_pin_stamps_the_time_and_bumps_the_version()
    {
        var note = NoteIn(NoteStatus.Active, pinned: true);

        Assert.Equal(LifecycleRefusal.None, NoteLifecycle.Archive(note, Later));

        Assert.Equal((NoteStatus.Archived, false, Later, 5L, Later), (note.Status, note.Pinned, note.ArchivedAt!.Value, note.Version, note.UpdatedAt));
        Assert.Null(note.TrashedAt);
    }

    [Fact]
    public void Trashing_from_active_or_archive_clears_the_pin_and_keeps_status_and_timestamps_in_agreement()
    {
        var fromActive = NoteIn(NoteStatus.Active, pinned: true);
        var fromArchive = NoteIn(NoteStatus.Archived);

        Assert.Equal(LifecycleRefusal.None, NoteLifecycle.Trash(fromActive, Later));
        Assert.Equal(LifecycleRefusal.None, NoteLifecycle.Trash(fromArchive, Later));

        foreach (var note in new[] { fromActive, fromArchive })
        {
            Assert.Equal(NoteStatus.Trash, note.Status);
            Assert.False(note.Pinned);
            Assert.Equal(Later, note.TrashedAt);
            Assert.Null(note.ArchivedAt);
            Assert.Equal(5, note.Version);
        }
    }

    [Theory]
    [InlineData(NoteStatus.Archived)]
    [InlineData(NoteStatus.Trash)]
    public void Restoring_always_gives_an_active_unpinned_note_without_lifecycle_timestamps(string from)
    {
        var note = NoteIn(from);

        Assert.Equal(LifecycleRefusal.None, NoteLifecycle.Restore(note, Later));

        Assert.Equal((NoteStatus.Active, false), (note.Status, note.Pinned));
        Assert.Null(note.ArchivedAt);
        Assert.Null(note.TrashedAt);
        Assert.Equal(5, note.Version);
    }

    [Fact]
    public void A_refused_transition_changes_nothing_at_all()
    {
        var note = NoteIn(NoteStatus.Trash);

        Assert.Equal(LifecycleRefusal.WrongState, NoteLifecycle.Archive(note, Later));
        Assert.Equal(LifecycleRefusal.WrongState, NoteLifecycle.Trash(note, Later));
        Assert.Equal(LifecycleRefusal.WrongState, NoteLifecycle.Restore(NoteIn(NoteStatus.Active), Later));

        Assert.Equal((NoteStatus.Trash, 4L, Now), (note.Status, note.Version, note.UpdatedAt));
    }

    [Fact]
    public void Trash_expires_exactly_when_the_retention_is_over_and_only_for_trashed_notes()
    {
        var trashed = NoteIn(NoteStatus.Trash);
        var retention = Duration.FromDays(NoteLifecycle.DefaultTrashRetentionDays);

        Assert.False(NoteLifecycle.IsExpired(trashed, Now + retention - Duration.FromTicks(1), retention));
        Assert.True(NoteLifecycle.IsExpired(trashed, Now + retention, retention));
        Assert.True(NoteLifecycle.IsExpired(trashed, Now + Duration.FromDays(7), Duration.FromDays(7))); // a configured shorter retention
        Assert.False(NoteLifecycle.IsExpired(NoteIn(NoteStatus.Archived), Now + Duration.FromDays(400), retention));
        Assert.False(NoteLifecycle.IsExpired(NoteIn(NoteStatus.Active), Now + Duration.FromDays(400), retention));
    }
}

public sealed class NoteTextTests
{
    [Fact]
    public void Length_counts_characters_not_UTF16_units_or_bytes()
    {
        Assert.Equal(3, NoteText.Length("a😀é"));
        Assert.True(NoteText.FitsIn(string.Concat(Enumerable.Repeat("😀", 10)), 10));
        Assert.False(NoteText.FitsIn(string.Concat(Enumerable.Repeat("😀", 11)), 10));
        Assert.True(NoteText.FitsIn(string.Empty, 0));
    }

    [Theory]
    [InlineData("plain", true)]
    [InlineData("tab\tnewline\r\n and 😀 and שלום", true)]
    [InlineData("nul\0inside", false)]
    public void Only_text_the_database_can_hold_is_storable(string text, bool storable) => Assert.Equal(storable, NoteText.IsStorable(text));

    [Fact]
    public void Unpaired_surrogates_are_not_storable_but_a_proper_pair_is()
    {
        // Built at run time: the test framework would replace a lone surrogate in InlineData with U+FFFD before the test saw it.
        var high = ((char)0xD83D).ToString();
        var low = ((char)0xDE00).ToString();

        Assert.True(NoteText.IsStorable("pair " + high + low));
        Assert.False(NoteText.IsStorable("lone high " + high + " then text"));
        Assert.False(NoteText.IsStorable("lone low " + low + " then text"));
        Assert.False(NoteText.IsStorable("high at the end " + high));
        Assert.False(NoteText.IsStorable(low + high)); // wrong order is not a pair
    }

    [Theory]
    [InlineData("  Plans  ", "Plans")]
    [InlineData("\t\n", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("Keep  inner   spacing", "Keep  inner   spacing")]
    public void Titles_are_trimmed_and_blank_means_no_title(string? input, string? expected) => Assert.Equal(expected, NoteText.NormalizeTitle(input));

    [Fact]
    public void A_snippet_collapses_whitespace_and_leaves_markup_as_plain_text()
    {
        Assert.Equal("a b <b>c</b> d", NoteText.Snippet("  a\n\n b\t<b>c</b>\r\n d  "));
        Assert.Equal(string.Empty, NoteText.Snippet("   \n\t "));
        Assert.Equal(string.Empty, NoteText.Snippet(null));
    }

    [Fact]
    public void A_snippet_is_cut_at_200_characters_on_a_character_boundary_with_an_ellipsis()
    {
        var exact = new string('x', NoteText.SnippetLength);
        Assert.Equal(exact, NoteText.Snippet(exact));

        var cut = NoteText.Snippet(exact + "y");
        Assert.Equal(exact + "…", cut);

        var emoji = NoteText.Snippet(string.Concat(Enumerable.Repeat("😀", 250)));
        Assert.Equal(NoteText.SnippetLength + 1, NoteText.Length(emoji)); // 200 whole emoji, never half of one, plus the ellipsis
        Assert.True(NoteText.IsStorable(emoji));
    }

    [Fact]
    public void A_snippet_of_a_huge_body_does_not_need_the_whole_body()
    {
        var huge = string.Concat(Enumerable.Repeat("word ", 20_000)); // 100 000 characters

        var snippet = NoteText.Snippet(huge);

        Assert.True(NoteText.Length(snippet) <= NoteText.SnippetLength + 1);
        Assert.EndsWith("…", snippet);
    }
}

public sealed class NotePatchParsingTests
{
    [Fact]
    public void Absent_fields_stay_absent_and_null_is_only_meaningful_for_the_title()
    {
        var titleCleared = NotePatchParser.Parse("{\"title\":null}");
        var bodyOnly = NotePatchParser.Parse("{\"body\":\"x\"}");

        Assert.True(titleCleared.HasTitle);
        Assert.Null(titleCleared.Title);
        Assert.False(titleCleared.IsEmpty);
        Assert.False(bodyOnly.HasTitle);
        Assert.Equal("x", bodyOnly.Body);
        Assert.True(NotePatchParser.Parse("{}").IsEmpty);
    }

    [Theory]
    [InlineData("{\"body\":null}")]
    [InlineData("{\"completed\":null}")]
    [InlineData("{\"pinned\":null}")]
    [InlineData("{\"tagIds\":null}")]
    [InlineData("{\"tagIds\":[1]}")]
    [InlineData("{\"tagIds\":[\"x\"]}")]
    [InlineData("{\"unknown\":1}")]
    [InlineData("{\"body\":\"a\",\"body\":\"b\"}")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{")]
    public void Anything_else_is_refused_as_a_malformed_request(string json) =>
        Assert.ThrowsAny<BadHttpRequestException>(() => NotePatchParser.Parse(json));

    [Fact]
    public void Instants_are_written_as_UTC_RFC_3339_and_read_back_exactly()
    {
        var options = new JsonSerializerOptions { Converters = { new InstantJsonConverter() } };
        var instant = Instant.FromUtc(2026, 2, 3, 4, 5, 6) + Duration.FromTicks(1234560);

        var json = JsonSerializer.Serialize(instant, options);

        Assert.Equal("\"2026-02-03T04:05:06.123456Z\"", json);
        Assert.Equal(instant, JsonSerializer.Deserialize<Instant>(json, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Instant>("\"yesterday\"", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Instant>("12", options));
    }
}
