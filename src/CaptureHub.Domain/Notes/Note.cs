using NodaTime;

namespace CaptureHub.Domain.Notes;

public sealed class Note : IOwnedEntity
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public string Type { get; set; } = NoteType.Note;

    public string? Title { get; set; }

    public string Body { get; set; } = string.Empty;

    /// <summary>The text exactly as captured, before any command parsing.</summary>
    public string? OriginalText { get; set; }

    public string Source { get; set; } = NoteSource.Web;

    public string Status { get; set; } = NoteStatus.Active;

    public bool Completed { get; set; }

    public bool Pinned { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public Instant? TrashedAt { get; set; }

    public Instant? ArchivedAt { get; set; }

    public long ManualRank { get; set; }

    /// <summary>Starts at 1 and increases on every change; the REST ETag is this number (spec 06).</summary>
    public long Version { get; set; } = 1;
}
