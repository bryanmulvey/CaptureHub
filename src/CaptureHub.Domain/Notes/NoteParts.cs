using NodaTime;

namespace CaptureHub.Domain.Notes;

public sealed class ChecklistItem : IOwnedEntity
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public Guid NoteId { get; set; }

    public string Text { get; set; } = string.Empty;

    public bool Completed { get; set; }

    public long Position { get; set; }

    public Instant? CompletedAt { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public long Version { get; set; } = 1;
}

/// <summary>File metadata. Bytes live on the private volume under <see cref="StorageKey"/>; there is no public URL.</summary>
public sealed class Attachment : IOwnedEntity
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public Guid NoteId { get; set; }

    /// <summary>Display only. Never used to build a path.</summary>
    public string OriginalFilename { get; set; } = string.Empty;

    public string MediaType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    /// <summary>64 lowercase hex characters.</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>Opaque random relative path chosen by the server.</summary>
    public string StorageKey { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}
