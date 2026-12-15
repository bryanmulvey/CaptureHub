using CaptureHub.Application.Api;
using CaptureHub.Application.Auditing;
using CaptureHub.Application.Notes;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Notes;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CaptureHub.Infrastructure.Notes;

/// <summary>
/// The note use cases (T04). Every query carries an explicit owner predicate in addition to the context's fail-closed filter,
/// and the owner always comes from <see cref="IOwnerContext"/>. A mutation follows one order, which the API contract fixes:
/// replay a remembered Idempotency-Key, find the note (404 for missing and foreign alike), check If-Match (428, 400, 412),
/// check the lifecycle (409), change it, and commit the change together with its idempotency record.
/// </summary>
internal sealed class NoteService(
    AppDbContext db,
    IOwnerContext owner,
    IClock clock,
    IIdempotencyStore idempotencyStore,
    IAuditLog audit,
    NoteCursorCodec cursors) : INoteService
{
    private const int SnippetSource = 1000;

    // ------------------------------------------------------------------ create

    public async Task<NoteResult> CreateAsync(CreateNoteCommand command, IdempotencyRequest? idempotency, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        if (await ReplayOrConflictAsync(idempotency, cancellationToken) is { } remembered)
        {
            return remembered;
        }

        var title = NoteText.NormalizeTitle(command.Title);
        var errors = new Dictionary<string, string[]>();
        ValidateText(errors, "title", title, NoteLimits.TitleMaxLength, "title");
        ValidateText(errors, "body", command.Body, NoteLimits.BodyMaxLength, "body");

        var type = command.Type ?? NoteType.Note;
        if (!NoteType.All.Contains(type))
        {
            errors["type"] = ["Choose note or checklist."];
        }
        else if (type == NoteType.Checklist || command.Items is { Count: > 0 })
        {
            // Checklist creation arrives with T08; until then it is refused rather than half-implemented.
            errors["type"] = ["Checklists are not available yet."];
        }
        else if (title is null && NoteText.IsBlank(command.Body))
        {
            errors["body"] = ["Enter some text or a title."];
        }

        var tags = await ResolveTagsAsync(ownerId, command.TagIds, errors, cancellationToken);
        if (errors.Count > 0)
        {
            return new NoteResult(NoteResultKind.ValidationFailed) { Errors = errors };
        }

        var now = clock.GetCurrentInstant();
        var note = new Note
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Type = type,
            Title = title,
            Body = command.Body,
            OriginalText = command.Body.Length == 0 ? null : command.Body, // the text exactly as submitted
            Source = command.Source,
            Status = NoteStatus.Active,
            Pinned = command.Pinned,
            CreatedAt = now,
            UpdatedAt = now,
            ManualRank = NewManualRank(now),
            Version = 1,
        };
        db.Notes.Add(note);
        foreach (var tag in tags)
        {
            db.NoteTags.Add(new NoteTag { OwnerId = ownerId, NoteId = note.Id, TagId = tag.Id, CreatedAt = now, Origin = NoteTagOrigin.Manual });
        }

        var dto = ToDto(note, [.. tags.Select(ToTagDto)], [], []);
        Stage(idempotency, 201, dto);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (idempotency is not null)
        {
            // Another request with the same key committed first; its response is the answer.
            db.ChangeTracker.Clear();
            return await ReplayOrConflictAsync(idempotency, cancellationToken) ?? throw new InvalidOperationException("The note could not be saved.");
        }

        return new NoteResult(NoteResultKind.Created) { Note = dto };
    }

    // ------------------------------------------------------------------ read

    public async Task<NoteResult> GetAsync(Guid noteId, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var note = await db.Notes.AsNoTracking().FirstOrDefaultAsync(n => n.OwnerId == ownerId && n.Id == noteId, cancellationToken);
        return note is null
            ? new NoteResult(NoteResultKind.NotFound)
            : new NoteResult(NoteResultKind.Ok) { Note = await LoadDtoAsync(note, null, cancellationToken) };
    }

    // ------------------------------------------------------------------ update

    public Task<NoteResult> UpdateAsync(Guid noteId, UpdateNoteCommand command, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken) =>
        MutateAsync(noteId, ifMatch, idempotency, async (note, now) =>
        {
            if (!NoteLifecycle.CanEdit(note.Status))
            {
                return Refused("A note in the trash cannot be edited. Restore it first.");
            }

            var errors = new Dictionary<string, string[]>();
            var changed = false;

            string? title = note.Title;
            if (command.HasTitle)
            {
                title = NoteText.NormalizeTitle(command.Title);
                ValidateText(errors, "title", title, NoteLimits.TitleMaxLength, "title");
                changed |= !string.Equals(title, note.Title, StringComparison.Ordinal);
            }

            var body = note.Body;
            if (command.Body is not null)
            {
                body = command.Body;
                ValidateText(errors, "body", body, NoteLimits.BodyMaxLength, "body");
                changed |= !string.Equals(body, note.Body, StringComparison.Ordinal);
            }

            if (note.Type == NoteType.Checklist && title is null)
            {
                errors["title"] = ["A checklist needs a title."];
            }
            else if (note.Type == NoteType.Note && title is null && NoteText.IsBlank(body))
            {
                errors["body"] = ["A note needs some text or a title."];
            }

            if (command.Pinned is true && !NoteLifecycle.CanPin(note.Status))
            {
                return Refused("Only active notes can be pinned.");
            }

            IReadOnlyList<TagDto>? resultTags = null;
            var tagIdsToSet = command.TagIds;
            List<Tag> desiredTags = [];
            if (tagIdsToSet is not null)
            {
                desiredTags = await ResolveTagsAsync(note.OwnerId, tagIdsToSet, errors, cancellationToken);
            }

            if (errors.Count > 0)
            {
                return new Mutation(MutationKind.Invalid) { Errors = errors };
            }

            if (command.Completed is { } completed && completed != note.Completed)
            {
                note.Completed = completed;
                changed = true;
            }

            if (command.Pinned is { } pinned && pinned != note.Pinned)
            {
                note.Pinned = pinned;
                changed = true;
            }

            if (tagIdsToSet is not null)
            {
                changed |= await ReplaceTagsAsync(note, desiredTags, now, cancellationToken);
                resultTags = [.. desiredTags.OrderBy(t => t.SortOrder).ThenBy(t => t.NormalizedName, StringComparer.Ordinal).ThenBy(t => t.Id).Select(ToTagDto)];
            }

            if (!changed)
            {
                return new Mutation(MutationKind.Unchanged);
            }

            note.Title = title;
            note.Body = body;
            NoteLifecycle.Touch(note, now);
            return new Mutation(MutationKind.Changed) { Tags = resultTags };
        }, successStatus: 200, cancellationToken);

    public Task<NoteResult> ArchiveAsync(Guid noteId, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken) =>
        MutateAsync(noteId, ifMatch, idempotency, (note, now) => Task.FromResult(
            NoteLifecycle.Archive(note, now) == LifecycleRefusal.None ? new Mutation(MutationKind.Changed) : Refused("Only an active note can be archived.")),
            successStatus: 200, cancellationToken);

    public Task<NoteResult> TrashAsync(Guid noteId, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken) =>
        MutateAsync(noteId, ifMatch, idempotency, (note, now) => Task.FromResult(
            NoteLifecycle.Trash(note, now) == LifecycleRefusal.None ? new Mutation(MutationKind.Changed) : Refused("The note is already in the trash.")),
            successStatus: 200, cancellationToken);

    public Task<NoteResult> RestoreAsync(Guid noteId, string? ifMatch, IdempotencyRequest? idempotency, CancellationToken cancellationToken) =>
        MutateAsync(noteId, ifMatch, idempotency, (note, now) => Task.FromResult(
            NoteLifecycle.Restore(note, now) == LifecycleRefusal.None ? new Mutation(MutationKind.Changed) : Refused("Only an archived or trashed note can be restored.")),
            successStatus: 200, cancellationToken);

    public async Task<NoteResult> PurgeAsync(Guid noteId, string? ifMatch, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var note = await db.Notes.FirstOrDefaultAsync(n => n.OwnerId == ownerId && n.Id == noteId, cancellationToken);
        if (note is null)
        {
            return new NoteResult(NoteResultKind.NotFound);
        }

        if (CheckPrecondition(ifMatch, note.Version) is { } refused)
        {
            return refused;
        }

        if (!NoteLifecycle.CanPurge(note.Status))
        {
            return new NoteResult(NoteResultKind.WrongState) { Detail = "Only a note in the trash can be deleted permanently." };
        }

        db.Notes.Remove(note); // owned children (tag links, items, attachment rows) go with it through their cascading foreign keys
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await ChangedUnderUsAsync(noteId, cancellationToken);
        }

        await audit.RecordAsync(AuditAction.NotePurged, ownerId, cancellationToken);
        return new NoteResult(NoteResultKind.NoContent);
    }

    // ------------------------------------------------------------------ list

    public async Task<ListNotesResult> ListAsync(ListNotesQuery query, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var errors = new Dictionary<string, string[]>();
        var status = query.Status ?? NoteStatus.Active;
        if (status != NoteStatusFilter.All && !NoteStatus.All.Contains(status))
        {
            errors["status"] = ["Choose active, archived, trash or all."];
        }

        if (query.Type is not null && !NoteType.All.Contains(query.Type))
        {
            errors["type"] = ["Choose note or checklist."];
        }

        var sort = query.Sort ?? NoteSortOrder.Newest;
        if (sort is not (NoteSortOrder.Newest or NoteSortOrder.Oldest or NoteSortOrder.Manual))
        {
            errors["sort"] = [sort == NoteSortOrder.Relevance ? "Sorting by relevance needs a search query." : "Choose newest, oldest or manual."];
        }

        if (query.Limit is < 1 or > NoteListLimits.MaxLimit)
        {
            errors["limit"] = [$"Choose a limit from 1 to {NoteListLimits.MaxLimit}."];
        }

        if (query.CreatedFrom is { } from && query.CreatedTo is { } to && from >= to)
        {
            errors["createdTo"] = ["The end of the range must be after its start."];
        }

        if (query.TagMode is not null && query.TagMode is not (TagFilterMode.All or TagFilterMode.Any))
        {
            errors["tagMode"] = ["Choose all or any."];
        }

        var tagFilter = errors.Count == 0 ? await PlanTagFilterAsync(ownerId, query, errors, cancellationToken) : null;
        if (errors.Count > 0)
        {
            return new ListNotesResult(ListNotesResultKind.ValidationFailed) { Errors = errors };
        }

        var filterHash = NoteCursorCodec.FilterHash(query, status, sort);
        NoteCursor? after = null;
        if (query.Cursor is not null)
        {
            if (query.Cursor.Length > NoteListLimits.MaxCursorLength
                || !cursors.TryUnprotect(query.Cursor, out var decoded)
                || decoded.Owner != ownerId
                || !string.Equals(decoded.Filter, filterHash, StringComparison.Ordinal))
            {
                return new ListNotesResult(ListNotesResultKind.InvalidCursor);
            }

            after = decoded;
        }

        var notes = db.Notes.AsNoTracking().Where(n => n.OwnerId == ownerId);
        if (status != NoteStatusFilter.All)
        {
            notes = notes.Where(n => n.Status == status);
        }

        if (query.Type is not null)
        {
            notes = notes.Where(n => n.Type == query.Type);
        }

        if (query.Pinned is { } pinnedFilter)
        {
            notes = notes.Where(n => n.Pinned == pinnedFilter);
        }

        if (query.Completed is { } completedFilter)
        {
            notes = notes.Where(n => n.Completed == completedFilter);
        }

        if (tagFilter is not null)
        {
            notes = ApplyTagFilter(notes, ownerId, tagFilter);
        }

        if (query.CreatedFrom is { } createdFrom)
        {
            notes = notes.Where(n => n.CreatedAt >= createdFrom); // the range is half-open: [from, to)
        }

        if (query.CreatedTo is { } createdTo)
        {
            notes = notes.Where(n => n.CreatedAt < createdTo);
        }

        // Stable total order: the sort keys, then the ID, so a page boundary never repeats or skips a row (spec 05).
        notes = sort switch
        {
            NoteSortOrder.Oldest => ApplyAfterOldest(notes, after).OrderByDescending(n => n.Pinned).ThenBy(n => n.CreatedAt).ThenBy(n => n.Id),
            NoteSortOrder.Manual => ApplyAfterManual(notes, after).OrderBy(n => n.ManualRank).ThenBy(n => n.Id),
            _ => ApplyAfterNewest(notes, after).OrderByDescending(n => n.Pinned).ThenByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id),
        };

        var rows = await notes
            .Take(query.Limit + 1)
            .Select(n => new
            {
                n.Id,
                n.Type,
                n.Title,
                Head = n.Body.Length > SnippetSource ? n.Body.Substring(0, SnippetSource) : n.Body,
                n.Source,
                n.Status,
                n.Completed,
                n.Pinned,
                n.CreatedAt,
                n.UpdatedAt,
                n.ManualRank,
                n.Version,
            })
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > query.Limit;
        var page = hasMore ? rows.Take(query.Limit).ToList() : rows;
        var ids = page.Select(r => r.Id).ToList();

        var tagsByNote = await LoadTagsAsync(ownerId, ids, cancellationToken);
        var attachmentCounts = await db.Attachments.AsNoTracking()
            .Where(a => a.OwnerId == ownerId && ids.Contains(a.NoteId))
            .GroupBy(a => a.NoteId)
            .Select(g => new { NoteId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.NoteId, g => g.Count, cancellationToken);
        var itemCounts = await db.ChecklistItems.AsNoTracking()
            .Where(i => i.OwnerId == ownerId && ids.Contains(i.NoteId))
            .GroupBy(i => i.NoteId)
            .Select(g => new { NoteId = g.Key, Total = g.Count(), Done = g.Count(i => i.Completed) })
            .ToDictionaryAsync(g => g.NoteId, g => (g.Total, g.Done), cancellationToken);

        var summaries = page.Select(r => new NoteSummaryDto(
            r.Id,
            r.Type,
            r.Title,
            NoteText.Snippet(r.Head),
            r.Source,
            r.Status,
            r.Completed,
            r.Pinned,
            r.CreatedAt,
            r.UpdatedAt,
            r.Version,
            tagsByNote.GetValueOrDefault(r.Id) ?? [],
            attachmentCounts.GetValueOrDefault(r.Id),
            itemCounts.GetValueOrDefault(r.Id).Total,
            itemCounts.GetValueOrDefault(r.Id).Done)).ToList();

        string? next = null;
        if (hasMore)
        {
            var last = page[^1];
            next = cursors.Protect(new NoteCursor(1, ownerId, filterHash, last.Pinned, last.CreatedAt.ToUnixTimeTicks(), last.ManualRank, last.Id));
        }

        return new ListNotesResult(ListNotesResultKind.Ok) { Page = new NotePageDto(summaries, next) };
    }

    /// <summary>The tags a list must match, each already expanded to the tags that count as it (itself, and its descendants when asked).</summary>
    private sealed record TagFilterPlan(bool MatchAll, IReadOnlyList<Guid[]> Sets);

    /// <summary>
    /// Checks that every tag in the filter is the caller's own (a missing tag and someone else's tag get the same answer) and
    /// expands each to the set of tag IDs that satisfy it. Returns null when the request has no tag filter.
    /// </summary>
    private async Task<TagFilterPlan?> PlanTagFilterAsync(Guid ownerId, ListNotesQuery query, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (query.TagIds is not { Count: > 0 } requested)
        {
            return null;
        }

        var wanted = requested.Distinct().ToList();
        if (wanted.Count > NoteListLimits.MaxTagFilter)
        {
            errors["tagIds"] = [$"Filter by at most {NoteListLimits.MaxTagFilter} tags."];
            return null;
        }

        var nodes = await db.Tags.AsNoTracking()
            .Where(t => t.OwnerId == ownerId)
            .Select(t => new TagNode(t.Id, t.ParentId, t.SortOrder, t.NormalizedName))
            .ToListAsync(cancellationToken);
        var tree = new TagTree(nodes);
        if (wanted.Any(id => !tree.Contains(id)))
        {
            errors["tagIds"] = ["One or more tags do not exist."];
            return null;
        }

        var expand = query.IncludeDescendants == true;
        var sets = wanted.Select(id => expand ? [id, .. tree.DescendantsOf(id)] : new[] { id }).ToList();
        return new TagFilterPlan(query.TagMode != TagFilterMode.Any, sets);
    }

    private IQueryable<Note> ApplyTagFilter(IQueryable<Note> notes, Guid ownerId, TagFilterPlan plan)
    {
        if (plan.MatchAll)
        {
            // Every selected tag must be present, either itself or (when expanding) one of its descendants.
            foreach (var set in plan.Sets)
            {
                var accepted = set;
                notes = notes.Where(n => db.NoteTags.Any(l => l.OwnerId == ownerId && l.NoteId == n.Id && accepted.Contains(l.TagId)));
            }

            return notes;
        }

        var union = plan.Sets.SelectMany(s => s).Distinct().ToArray();
        return notes.Where(n => db.NoteTags.Any(l => l.OwnerId == ownerId && l.NoteId == n.Id && union.Contains(l.TagId)));
    }

    private static IQueryable<Note> ApplyAfterNewest(IQueryable<Note> notes, NoteCursor? after)
    {
        if (after is null)
        {
            return notes;
        }

        var created = Instant.FromUnixTimeTicks(after.CreatedTicks);
        var id = after.Id;
        return after.Pinned
            ? notes.Where(n => !n.Pinned || n.CreatedAt < created || (n.CreatedAt == created && n.Id.CompareTo(id) < 0))
            : notes.Where(n => !n.Pinned && (n.CreatedAt < created || (n.CreatedAt == created && n.Id.CompareTo(id) < 0)));
    }

    private static IQueryable<Note> ApplyAfterOldest(IQueryable<Note> notes, NoteCursor? after)
    {
        if (after is null)
        {
            return notes;
        }

        var created = Instant.FromUnixTimeTicks(after.CreatedTicks);
        var id = after.Id;
        return after.Pinned
            ? notes.Where(n => !n.Pinned || n.CreatedAt > created || (n.CreatedAt == created && n.Id.CompareTo(id) > 0))
            : notes.Where(n => !n.Pinned && (n.CreatedAt > created || (n.CreatedAt == created && n.Id.CompareTo(id) > 0)));
    }

    private static IQueryable<Note> ApplyAfterManual(IQueryable<Note> notes, NoteCursor? after)
    {
        if (after is null)
        {
            return notes;
        }

        var rank = after.Rank;
        var id = after.Id;
        return notes.Where(n => n.ManualRank > rank || (n.ManualRank == rank && n.Id.CompareTo(id) > 0));
    }

    // ------------------------------------------------------------------ shared mutation flow

    private enum MutationKind
    {
        Changed,
        Unchanged,
        Refused,
        Invalid,
    }

    private sealed record Mutation(MutationKind Kind)
    {
        public string? Detail { get; init; }

        public IReadOnlyDictionary<string, string[]>? Errors { get; init; }

        public IReadOnlyList<TagDto>? Tags { get; init; }
    }

    private static Mutation Refused(string detail) => new(MutationKind.Refused) { Detail = detail };

    private async Task<NoteResult> MutateAsync(
        Guid noteId,
        string? ifMatch,
        IdempotencyRequest? idempotency,
        Func<Note, Instant, Task<Mutation>> mutate,
        int successStatus,
        CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        if (await ReplayOrConflictAsync(idempotency, cancellationToken) is { } remembered)
        {
            return remembered;
        }

        var note = await db.Notes.FirstOrDefaultAsync(n => n.OwnerId == ownerId && n.Id == noteId, cancellationToken);
        if (note is null)
        {
            return new NoteResult(NoteResultKind.NotFound);
        }

        if (CheckPrecondition(ifMatch, note.Version) is { } refused)
        {
            return refused;
        }

        var outcome = await mutate(note, clock.GetCurrentInstant());
        switch (outcome.Kind)
        {
            case MutationKind.Refused:
                return new NoteResult(NoteResultKind.WrongState) { Detail = outcome.Detail };
            case MutationKind.Invalid:
                return new NoteResult(NoteResultKind.ValidationFailed) { Errors = outcome.Errors };
            case MutationKind.Unchanged:
                // Nothing differs, so nothing is written and the version stays: a no-op must not invalidate another editor's ETag.
                return new NoteResult(NoteResultKind.Ok) { Note = await LoadDtoAsync(note, null, cancellationToken) };
        }

        var dto = await LoadDtoAsync(note, outcome.Tags, cancellationToken);
        Stage(idempotency, successStatus, dto);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await ReplayAfterRaceAsync(idempotency, cancellationToken) ?? await ChangedUnderUsAsync(noteId, cancellationToken);
        }
        catch (DbUpdateException) when (idempotency is not null)
        {
            return await ReplayAfterRaceAsync(idempotency, cancellationToken) ?? throw new InvalidOperationException("The note could not be saved.");
        }

        return new NoteResult(NoteResultKind.Ok) { Note = dto };
    }

    /// <summary>Returns the stored response for a key already used with this request, or the 409 for a key used with another.</summary>
    private async Task<NoteResult?> ReplayOrConflictAsync(IdempotencyRequest? idempotency, CancellationToken cancellationToken)
    {
        if (idempotency is null)
        {
            return null;
        }

        var lookup = await idempotencyStore.FindAsync(idempotency.Method, idempotency.Route, idempotency.Key, idempotency.Fingerprint, cancellationToken);
        return lookup.Outcome switch
        {
            IdempotencyOutcome.Replay => new NoteResult(NoteResultKind.Replayed) { Replay = lookup.Response },
            IdempotencyOutcome.Conflict => new NoteResult(NoteResultKind.IdempotencyKeyReused),
            _ => null,
        };
    }

    /// <summary>After a failed save: if a concurrent request with the same key committed, its response is the answer.</summary>
    private async Task<NoteResult?> ReplayAfterRaceAsync(IdempotencyRequest? idempotency, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        return await ReplayOrConflictAsync(idempotency, cancellationToken);
    }

    private async Task<NoteResult> ChangedUnderUsAsync(Guid noteId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var ownerId = owner.OwnerId;
        var current = await db.Notes.AsNoTracking().Where(n => n.OwnerId == ownerId && n.Id == noteId).Select(n => (long?)n.Version).FirstOrDefaultAsync(cancellationToken);
        return current is null
            ? new NoteResult(NoteResultKind.NotFound)
            : new NoteResult(NoteResultKind.PreconditionFailed) { CurrentVersion = current };
    }

    private static NoteResult? CheckPrecondition(string? ifMatch, long currentVersion) =>
        Preconditions.Check(ifMatch, currentVersion) switch
        {
            PreconditionOutcome.Missing => new NoteResult(NoteResultKind.PreconditionRequired),
            PreconditionOutcome.Malformed => new NoteResult(NoteResultKind.PreconditionMalformed),
            PreconditionOutcome.Stale => new NoteResult(NoteResultKind.PreconditionFailed) { CurrentVersion = currentVersion },
            _ => null,
        };

    private void Stage(IdempotencyRequest? idempotency, int status, NoteDto dto)
    {
        if (idempotency is not null)
        {
            idempotencyStore.Stage(idempotency.Method, idempotency.Route, idempotency.Key, idempotency.Fingerprint, new StoredResponse(status, idempotency.Serialize(dto)));
        }
    }

    // ------------------------------------------------------------------ tags

    private async Task<List<Tag>> ResolveTagsAsync(Guid ownerId, IReadOnlyList<Guid>? tagIds, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (tagIds is null or { Count: 0 })
        {
            return [];
        }

        if (tagIds.Count > 100 || tagIds.Distinct().Count() != tagIds.Count)
        {
            errors["tagIds"] = ["Send at most 100 different tags."];
            return [];
        }

        var found = await db.Tags.AsNoTracking().Where(t => t.OwnerId == ownerId && tagIds.Contains(t.Id)).ToListAsync(cancellationToken);
        if (found.Count != tagIds.Count)
        {
            // The same message for a tag that does not exist and one that belongs to someone else.
            errors["tagIds"] = ["One or more tags do not exist."];
            return [];
        }

        return found;
    }

    /// <summary>Makes the note's tags exactly the desired set. Links that stay keep their origin; new links are manual. True when anything changed.</summary>
    private async Task<bool> ReplaceTagsAsync(Note note, List<Tag> desired, Instant now, CancellationToken cancellationToken)
    {
        var existing = await db.NoteTags.Where(nt => nt.OwnerId == note.OwnerId && nt.NoteId == note.Id).ToListAsync(cancellationToken);
        var wanted = desired.Select(t => t.Id).ToHashSet();
        var changed = false;
        foreach (var link in existing.Where(l => !wanted.Contains(l.TagId)))
        {
            db.NoteTags.Remove(link);
            changed = true;
        }

        var present = existing.Select(l => l.TagId).ToHashSet();
        foreach (var tag in desired.Where(t => !present.Contains(t.Id)))
        {
            db.NoteTags.Add(new NoteTag { OwnerId = note.OwnerId, NoteId = note.Id, TagId = tag.Id, CreatedAt = now, Origin = NoteTagOrigin.Manual });
            changed = true;
        }

        return changed;
    }

    private async Task<Dictionary<Guid, IReadOnlyList<TagDto>>> LoadTagsAsync(Guid ownerId, IReadOnlyCollection<Guid> noteIds, CancellationToken cancellationToken)
    {
        if (noteIds.Count == 0)
        {
            return [];
        }

        var rows = await (
            from link in db.NoteTags.AsNoTracking()
            join tag in db.Tags.AsNoTracking() on new { link.OwnerId, link.TagId } equals new { tag.OwnerId, TagId = tag.Id }
            where link.OwnerId == ownerId && noteIds.Contains(link.NoteId)
            orderby tag.SortOrder, tag.NormalizedName, tag.Id
            select new { link.NoteId, Tag = tag }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.NoteId).ToDictionary(g => g.Key, g => (IReadOnlyList<TagDto>)[.. g.Select(r => ToTagDto(r.Tag))]);
    }

    // ------------------------------------------------------------------ mapping and validation

    private async Task<NoteDto> LoadDtoAsync(Note note, IReadOnlyList<TagDto>? tags, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        tags ??= (await LoadTagsAsync(ownerId, [note.Id], cancellationToken)).GetValueOrDefault(note.Id) ?? [];
        var attachments = await db.Attachments.AsNoTracking()
            .Where(a => a.OwnerId == ownerId && a.NoteId == note.Id)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new AttachmentDto(a.Id, a.NoteId, a.OriginalFilename, a.MediaType, a.SizeBytes, a.Sha256, a.CreatedAt))
            .ToListAsync(cancellationToken);
        var items = await db.ChecklistItems.AsNoTracking()
            .Where(i => i.OwnerId == ownerId && i.NoteId == note.Id)
            .OrderBy(i => i.Position).ThenBy(i => i.Id)
            .Select(i => new ItemDto(i.Id, i.Text, i.Completed, i.Position, i.CompletedAt, i.Version))
            .ToListAsync(cancellationToken);
        return ToDto(note, tags, attachments, items);
    }

    private static NoteDto ToDto(Note n, IReadOnlyList<TagDto> tags, IReadOnlyList<AttachmentDto> attachments, IReadOnlyList<ItemDto> items) =>
        new(n.Id, n.Type, n.Title, n.Body, n.OriginalText, n.Source, n.Status, n.Completed, n.Pinned, n.CreatedAt, n.UpdatedAt, n.TrashedAt, n.ArchivedAt, n.ManualRank, n.Version, tags, attachments, items, []);

    private static TagDto ToTagDto(Tag t) => new(t.Id, t.Name, t.ParentId, t.Color, t.SortOrder, t.Version);

    /// <summary>New notes go to the top of the manual order: the rank is the negated creation time in microseconds, so later notes rank lower.</summary>
    private static long NewManualRank(Instant now) => -(now.ToUnixTimeTicks() / 10); // a tick is 100 ns, so ten ticks are one microsecond

    private static void ValidateText(Dictionary<string, string[]> errors, string field, string? text, int maxLength, string label)
    {
        if (text is null)
        {
            return;
        }

        if (!NoteText.IsStorable(text))
        {
            errors[field] = [$"The {label} contains characters that cannot be stored."];
        }
        else if (!NoteText.FitsIn(text, maxLength))
        {
            errors[field] = [$"The {label} can have at most {maxLength} characters."];
        }
    }
}
