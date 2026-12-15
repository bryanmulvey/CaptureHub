using CaptureHub.Application.Api;
using NodaTime;

namespace CaptureHub.Application.Notes;

public sealed record TagDto(Guid Id, string Name, Guid? ParentId, string Color, int SortOrder, long Version);

public sealed record ItemDto(Guid Id, string Text, bool Completed, long Position, Instant? CompletedAt, long Version);

public sealed record AttachmentDto(Guid Id, Guid NoteId, string Filename, string MediaType, long SizeBytes, string Sha256, Instant CreatedAt);

/// <summary>The full note as the contract's <c>Note</c> schema (reminders arrive with T12, until then the list is always empty).</summary>
public sealed record NoteDto(
    Guid Id,
    string Type,
    string? Title,
    string Body,
    string? OriginalText,
    string Source,
    string Status,
    bool Completed,
    bool Pinned,
    Instant CreatedAt,
    Instant UpdatedAt,
    Instant? TrashedAt,
    Instant? ArchivedAt,
    long ManualRank,
    long Version,
    IReadOnlyList<TagDto> Tags,
    IReadOnlyList<AttachmentDto> Attachments,
    IReadOnlyList<ItemDto> Items,
    IReadOnlyList<object> Reminders);

/// <summary>A list row: the contract's <c>NoteSummary</c>, with a plain-text snippet instead of the body.</summary>
public sealed record NoteSummaryDto(
    Guid Id,
    string Type,
    string? Title,
    string Snippet,
    string Source,
    string Status,
    bool Completed,
    bool Pinned,
    Instant CreatedAt,
    Instant UpdatedAt,
    long Version,
    IReadOnlyList<TagDto> Tags,
    int AttachmentCount,
    int ItemCount,
    int CompletedItemCount);

public sealed record NotePageDto(IReadOnlyList<NoteSummaryDto> Items, string? NextCursor);

/// <summary>An explicit create (<c>POST /notes</c>): no command parsing, no rules. The source comes from the transport.</summary>
public sealed record CreateNoteCommand(
    string Source,
    string Body,
    string? Title,
    string? Type,
    IReadOnlyList<Guid>? TagIds,
    IReadOnlyList<string>? Items,
    bool Pinned);

/// <summary>
/// A partial update. A <c>Has*</c> flag distinguishes "not sent" (leave unchanged) from "sent as null" (clear), which only the
/// title allows.
/// </summary>
public sealed record UpdateNoteCommand
{
    public bool HasTitle { get; init; }

    public string? Title { get; init; }

    public string? Body { get; init; }

    public bool? Completed { get; init; }

    public bool? Pinned { get; init; }

    public IReadOnlyList<Guid>? TagIds { get; init; }

    public bool IsEmpty => !HasTitle && Body is null && Completed is null && Pinned is null && TagIds is null;
}

public static class NoteSortOrder
{
    public const string Newest = "newest";
    public const string Oldest = "oldest";
    public const string Relevance = "relevance";
    public const string Manual = "manual";

    public static readonly IReadOnlyList<string> All = [Newest, Oldest, Relevance, Manual];
}

/// <summary>Status filter values; <c>all</c> means every status (the contract's <c>status=all</c>).</summary>
public static class NoteStatusFilter
{
    public const string All = "all";
}

public sealed record ListNotesQuery
{
    public string? Status { get; init; }

    public string? Type { get; init; }

    public bool? Pinned { get; init; }

    public bool? Completed { get; init; }

    /// <summary>Notes must carry these tags: all of them by default, any of them when <see cref="TagMode"/> is <c>any</c>.</summary>
    public IReadOnlyList<Guid>? TagIds { get; init; }

    /// <summary><c>all</c> (the default) or <c>any</c>.</summary>
    public string? TagMode { get; init; }

    /// <summary>Count a tag's descendants as that tag when matching.</summary>
    public bool? IncludeDescendants { get; init; }

    public Instant? CreatedFrom { get; init; }

    public Instant? CreatedTo { get; init; }

    public string? Sort { get; init; }

    public int Limit { get; init; } = NoteListLimits.DefaultLimit;

    public string? Cursor { get; init; }
}

public static class TagFilterMode
{
    public const string All = "all";
    public const string Any = "any";
}

public static class NoteListLimits
{
    public const int MaxTagFilter = 100;

    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;
    public const int MaxCursorLength = 2048;
}

public enum NoteResultKind
{
    Ok,
    Created,

    /// <summary>The same key and request were already completed; <see cref="NoteResult.Replay"/> is the stored response.</summary>
    Replayed,
    NoContent,
    NotFound,
    ValidationFailed,
    PreconditionRequired,
    PreconditionMalformed,

    /// <summary>412: the note changed since the caller read it. <see cref="NoteResult.CurrentVersion"/> is the current version.</summary>
    PreconditionFailed,

    /// <summary>409: the lifecycle does not allow this change from the note's current status.</summary>
    WrongState,
    IdempotencyKeyReused,
}

public sealed record NoteResult(NoteResultKind Kind)
{
    public NoteDto? Note { get; init; }

    public StoredResponse? Replay { get; init; }

    public long? CurrentVersion { get; init; }

    public string? Detail { get; init; }

    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }

    public bool Succeeded => Kind is NoteResultKind.Ok or NoteResultKind.Created or NoteResultKind.NoContent;
}

public enum ListNotesResultKind
{
    Ok,
    ValidationFailed,

    /// <summary>The cursor is not one this server issued for this owner and these filters (tampered, foreign, or for other filters).</summary>
    InvalidCursor,
}

public sealed record ListNotesResult(ListNotesResultKind Kind)
{
    public NotePageDto? Page { get; init; }

    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }
}

/// <summary>
/// The note use cases. API, MCP and background jobs call these and nothing else, so lifecycle, ownership and concurrency rules
/// live in one place. Every method works for the owner in <c>IOwnerContext</c>; no method takes an owner from its arguments.
/// </summary>
public interface INoteService
{
    Task<NoteResult> CreateAsync(CreateNoteCommand command, IdempotencyRequest? idempotency, CancellationToken cancellationToken);

    Task<NoteResult> GetAsync(Guid noteId, CancellationToken cancellationToken);

    /// <param name="ifMatch">The raw <c>If-Match</c> value (an ETag such as <c>"3"</c>), or null when the caller sent none.</param>
    Task<NoteResult> UpdateAsync(Guid noteId, UpdateNoteCommand command, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken);

    Task<NoteResult> ArchiveAsync(Guid noteId, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken);

    Task<NoteResult> TrashAsync(Guid noteId, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken);

    Task<NoteResult> RestoreAsync(Guid noteId, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken);

    /// <summary>Permanently removes a note that is in the trash, with its tags links, items and attachment metadata.</summary>
    Task<NoteResult> PurgeAsync(Guid noteId, string? ifMatch, CancellationToken cancellationToken);

    Task<ListNotesResult> ListAsync(ListNotesQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Retention for trashed notes (spec 05: kept 30 days by default, then purged). Runs for every owner, so it is the one use case that
/// deliberately looks across owners: it applies its own predicate and removes whole notes only.
/// </summary>
public interface ITrashRetention
{
    /// <summary>Purges notes trashed at least the retention period before now. Bounded per call; returns how many were removed.</summary>
    Task<int> PurgeExpiredAsync(int batchSize, CancellationToken cancellationToken);
}

/// <summary>How long a note stays in the trash before the retention job removes it (<c>TRASH_RETENTION_DAYS</c>, 1 to 365).</summary>
public sealed record TrashRetentionOptions(int Days)
{
    public NodaTime.Duration Retention => NodaTime.Duration.FromDays(Days);
}
