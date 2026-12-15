using CaptureHub.Application.Api;
using CaptureHub.Application.Notes;

namespace CaptureHub.Application.Tags;

public sealed record CreateTagCommand(string Name, Guid? ParentId, string? Color, int? SortOrder);

/// <summary>A partial update. A field that is absent is left alone; <see cref="HasParent"/> says the parent was sent, and a null <see cref="ParentId"/> then means "move to the top level".</summary>
public sealed record UpdateTagCommand
{
    public string? Name { get; init; }

    public bool HasParent { get; init; }

    public Guid? ParentId { get; init; }

    public string? Color { get; init; }

    public int? SortOrder { get; init; }

    public bool IsEmpty => Name is null && !HasParent && Color is null && SortOrder is null;
}

public sealed record TagPageDto(IReadOnlyList<TagDto> Items, string? NextCursor);

public enum TagResultKind
{
    Ok,
    Created,
    Replayed,
    NoContent,
    NotFound,
    ValidationFailed,

    /// <summary>409: a sibling already has this name, or deleting the tag would give two children the same name.</summary>
    Conflict,
    PreconditionRequired,
    PreconditionMalformed,
    PreconditionFailed,
    IdempotencyKeyReused,
    InvalidCursor,
}

public sealed record TagResult(TagResultKind Kind)
{
    public TagDto? Tag { get; init; }

    public TagPageDto? Page { get; init; }

    public StoredResponse? Replay { get; init; }

    public long? CurrentVersion { get; init; }

    public string? Detail { get; init; }

    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }
}

public static class TagListLimits
{
    public const int DefaultLimit = NoteListLimits.DefaultLimit;
    public const int MaxLimit = NoteListLimits.MaxLimit;
}

/// <summary>The tag use cases. Every method works for the owner in <c>IOwnerContext</c>.</summary>
public interface ITagService
{
    /// <summary>Tags in tree order: parents before their children, siblings by sort order then name.</summary>
    Task<TagResult> ListAsync(int limit, string? cursor, CancellationToken cancellationToken);

    Task<TagResult> CreateAsync(CreateTagCommand command, IdempotencyRequest? idempotency, CancellationToken cancellationToken);

    Task<TagResult> UpdateAsync(Guid tagId, UpdateTagCommand command, string? ifMatch, CancellationToken cancellationToken);

    /// <summary>Removes the tag and its assignments. Children move up to the deleted tag's parent unless a name would then collide (409).</summary>
    Task<TagResult> DeleteAsync(Guid tagId, string? ifMatch, CancellationToken cancellationToken);
}
