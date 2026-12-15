using NodaTime;

namespace CaptureHub.Domain.Notes;

/// <summary>Whether a lifecycle change was applied. A refusal becomes a 409 in the use case.</summary>
public enum LifecycleRefusal
{
    None,
    WrongState,
}

/// <summary>
/// The note lifecycle (spec 05): active → archived | trash, archived → active | trash, trash → active | purged.
/// Archiving or trashing clears the pin (pinning is for active notes only), and restoring always returns the note to active and
/// unpinned. Every change bumps the version and the update time, which is what the ETag and the optimistic-concurrency check
/// rely on. This type holds the rules only; it does no I/O, so the API, the MCP tools and the retention job share one definition.
/// </summary>
public static class NoteLifecycle
{
    /// <summary>Trash is kept for 30 days by default and then purged (spec 05); <c>TRASH_RETENTION_DAYS</c> can change it, 1 to 365.</summary>
    public const int DefaultTrashRetentionDays = 30;

    public static bool CanArchive(string status) => status == NoteStatus.Active;

    public static bool CanTrash(string status) => status is NoteStatus.Active or NoteStatus.Archived;

    public static bool CanRestore(string status) => status is NoteStatus.Archived or NoteStatus.Trash;

    /// <summary>Permanent removal is only for notes already in the trash; an active note is never hard-deleted through the API.</summary>
    public static bool CanPurge(string status) => status == NoteStatus.Trash;

    public static bool CanPin(string status) => status == NoteStatus.Active;

    /// <summary>A trashed note is read-only until it is restored; an archived note can still be edited.</summary>
    public static bool CanEdit(string status) => status != NoteStatus.Trash;

    public static bool IsExpired(Note note, Instant now, Duration retention) =>
        note.Status == NoteStatus.Trash && note.TrashedAt is { } trashedAt && trashedAt + retention <= now;

    public static LifecycleRefusal Archive(Note note, Instant now)
    {
        if (!CanArchive(note.Status))
        {
            return LifecycleRefusal.WrongState;
        }

        note.Status = NoteStatus.Archived;
        note.ArchivedAt = now;
        note.Pinned = false;
        Touch(note, now);
        return LifecycleRefusal.None;
    }

    public static LifecycleRefusal Trash(Note note, Instant now)
    {
        if (!CanTrash(note.Status))
        {
            return LifecycleRefusal.WrongState;
        }

        note.Status = NoteStatus.Trash;
        note.TrashedAt = now;
        note.ArchivedAt = null; // a note's status and its timestamps always agree: trash has trashed_at only
        note.Pinned = false;
        Touch(note, now);
        return LifecycleRefusal.None;
    }

    public static LifecycleRefusal Restore(Note note, Instant now)
    {
        if (!CanRestore(note.Status))
        {
            return LifecycleRefusal.WrongState;
        }

        note.Status = NoteStatus.Active;
        note.ArchivedAt = null;
        note.TrashedAt = null;
        note.Pinned = false;
        Touch(note, now);
        return LifecycleRefusal.None;
    }

    /// <summary>Marks the note as changed: version up by one and the update time set from the injected clock.</summary>
    public static void Touch(Note note, Instant now)
    {
        note.Version++;
        note.UpdatedAt = now;
    }
}
