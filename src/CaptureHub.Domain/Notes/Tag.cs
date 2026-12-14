using NodaTime;

namespace CaptureHub.Domain.Notes;

public sealed class Tag : IOwnedEntity
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>NFKC + invariant case fold of <see cref="Name"/>; sibling names are unique on this.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    public Guid? ParentId { get; set; }

    /// <summary>#RRGGBB.</summary>
    public string Color { get; set; } = "#64748b";

    public int SortOrder { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public long Version { get; set; } = 1;
}

public sealed class NoteTag : IOwnedEntity
{
    public Guid OwnerId { get; set; }

    public Guid NoteId { get; set; }

    public Guid TagId { get; set; }

    public Instant CreatedAt { get; set; }

    public string Origin { get; set; } = NoteTagOrigin.Manual;
}
