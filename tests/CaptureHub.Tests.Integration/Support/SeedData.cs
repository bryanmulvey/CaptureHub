using CaptureHub.Domain.Notes;
using CaptureHub.Infrastructure.Persistence;
using NodaTime;

namespace CaptureHub.Tests.Integration.Support;

/// <summary>The rows seeded for one owner, each carrying text that must never appear in another owner's responses.</summary>
public sealed record OwnerSeed(string Username, Guid OwnerId, Guid NoteId, Guid ItemId, Guid AttachmentId, Guid TagId)
{
    /// <summary>Distinctive text inside this owner's rows. Finding it in someone else's response is a leak.</summary>
    public string Marker => $"PRIVATE-{Username.ToUpperInvariant()}";

    /// <summary>Route parameter values for this owner's objects, keyed by the contract's parameter names.</summary>
    public IReadOnlyDictionary<string, string> Ids => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["noteId"] = NoteId.ToString(),
        ["itemId"] = ItemId.ToString(),
        ["attachmentId"] = AttachmentId.ToString(),
        ["tagId"] = TagId.ToString(),
    };
}

public static class SeedData
{
    /// <summary>One active note with a checklist item, an attachment record, a tag and the note-tag link.</summary>
    public static async Task<OwnerSeed> SeedAsync(AppDbContext db, Guid ownerId, string username, Instant now)
    {
        var marker = $"PRIVATE-{username.ToUpperInvariant()}";
        var seed = new OwnerSeed(username, ownerId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        db.Notes.Add(new Note
        {
            Id = seed.NoteId,
            OwnerId = ownerId,
            Type = NoteType.Checklist,
            Title = $"{marker} title",
            Body = $"{marker} body",
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Tags.Add(new Tag
        {
            Id = seed.TagId,
            OwnerId = ownerId,
            Name = $"{marker}-tag",
            NormalizedName = $"{marker}-tag".ToLowerInvariant(),
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync();

        db.ChecklistItems.Add(new ChecklistItem { Id = seed.ItemId, OwnerId = ownerId, NoteId = seed.NoteId, Text = $"{marker} item", CreatedAt = now, UpdatedAt = now });
        db.Attachments.Add(new Attachment
        {
            Id = seed.AttachmentId,
            OwnerId = ownerId,
            NoteId = seed.NoteId,
            OriginalFilename = $"{marker}.pdf",
            MediaType = "application/pdf",
            SizeBytes = 10,
            Sha256 = new string('a', 64),
            StorageKey = $"blob-{Guid.NewGuid():N}",
            CreatedAt = now,
        });
        db.NoteTags.Add(new NoteTag { OwnerId = ownerId, NoteId = seed.NoteId, TagId = seed.TagId, CreatedAt = now });
        await db.SaveChangesAsync();
        return seed;
    }
}
