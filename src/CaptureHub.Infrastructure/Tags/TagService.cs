using CaptureHub.Application.Api;
using CaptureHub.Application.Auditing;
using CaptureHub.Application.Notes;
using CaptureHub.Application.Security;
using CaptureHub.Application.Tags;
using CaptureHub.Domain.Notes;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NodaTime;

namespace CaptureHub.Infrastructure.Tags;

/// <summary>
/// The tag use cases (T05). At most 500 tags exist per owner, so each operation reads the owner's whole tree and applies the rules
/// (depth, cycles, sibling names) in memory; the unique index on (owner, parent, normalized name) is the backstop for a race.
/// Every query carries an explicit owner predicate in addition to the context's fail-closed filter.
/// </summary>
internal sealed class TagService(
    AppDbContext db,
    IOwnerContext owner,
    IClock clock,
    IIdempotencyStore idempotencyStore,
    IAuditLog audit,
    TagCursorCodec cursors) : ITagService
{
    private const int SortOrderLimit = 1_000_000_000;

    // ------------------------------------------------------------------ list

    public async Task<TagResult> ListAsync(int limit, string? cursor, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        if (limit is < 1 or > TagListLimits.MaxLimit)
        {
            return Invalid("limit", $"Choose a limit from 1 to {TagListLimits.MaxLimit}.");
        }

        var tags = await db.Tags.AsNoTracking().Where(t => t.OwnerId == ownerId).ToListAsync(cancellationToken);
        var byId = tags.ToDictionary(t => t.Id);
        var order = new TagTree(tags.Select(ToNode)).Order().ToList();

        var start = 0;
        if (cursor is not null)
        {
            if (cursor.Length > NoteListLimits.MaxCursorLength || !cursors.TryUnprotect(cursor, out var decoded) || decoded.Owner != ownerId)
            {
                return new TagResult(TagResultKind.InvalidCursor);
            }

            // Continue after the last tag the client saw; if it has been deleted since, continue from where it stood.
            var at = order.IndexOf(decoded.LastId);
            start = at >= 0 ? at + 1 : Math.Min(decoded.LastIndex, order.Count);
        }

        var window = order.Skip(start).Take(limit + 1).ToList();
        var hasMore = window.Count > limit;
        var pageIds = hasMore ? window.Take(limit).ToList() : window;
        string? next = null;
        if (hasMore)
        {
            next = cursors.Protect(new TagCursor(1, ownerId, pageIds[^1], start + pageIds.Count - 1));
        }

        return new TagResult(TagResultKind.Ok) { Page = new TagPageDto([.. pageIds.Select(id => ToDto(byId[id]))], next) };
    }

    // ------------------------------------------------------------------ create

    public async Task<TagResult> CreateAsync(CreateTagCommand command, IdempotencyRequest? idempotency, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        if (await ReplayOrConflictAsync(idempotency, cancellationToken) is { } remembered)
        {
            return remembered;
        }

        var errors = new Dictionary<string, string[]>();
        var name = ValidateName(command.Name, errors);
        var color = command.Color ?? TagRules.DefaultColor;
        ValidateColor(color, errors);
        ValidateSortOrder(command.SortOrder, errors);

        var tags = await db.Tags.AsNoTracking().Where(t => t.OwnerId == ownerId).ToListAsync(cancellationToken);
        if (tags.Count >= TagRules.MaxTagsPerOwner)
        {
            errors["request"] = [$"You can have at most {TagRules.MaxTagsPerOwner} tags."];
        }

        var tree = new TagTree(tags.Select(ToNode));
        if (command.ParentId is { } parentId)
        {
            if (!tree.Contains(parentId))
            {
                errors["parentId"] = ["The parent tag does not exist."]; // the same answer for a tag that is someone else's
            }
            else if (tree.DepthOf(parentId) + 1 > TagRules.MaxDepth)
            {
                errors["parentId"] = [$"Tags can be nested {TagRules.MaxDepth} levels deep."];
            }
        }

        if (errors.Count > 0)
        {
            return new TagResult(TagResultKind.ValidationFailed) { Errors = errors };
        }

        var normalized = TagRules.NormalizeName(name!);
        var siblings = tags.Where(t => t.ParentId == command.ParentId).ToList();
        if (siblings.Any(t => t.NormalizedName == normalized))
        {
            return new TagResult(TagResultKind.Conflict) { Detail = NameTaken };
        }

        var now = clock.GetCurrentInstant();
        var tag = new Tag
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Name = name!,
            NormalizedName = normalized,
            ParentId = command.ParentId,
            Color = color,
            SortOrder = command.SortOrder ?? (siblings.Count == 0 ? 0 : siblings.Max(t => t.SortOrder) + 1),
            CreatedAt = now,
            UpdatedAt = now,
            Version = 1,
        };
        db.Tags.Add(tag);
        var dto = ToDto(tag);
        Stage(idempotency, 201, dto);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            if (await ReplayOrConflictAsync(idempotency, cancellationToken) is { } replay)
            {
                return replay; // another request with the same key committed first
            }

            if (IsUniqueViolation(exception))
            {
                return new TagResult(TagResultKind.Conflict) { Detail = NameTaken };
            }

            throw;
        }

        return new TagResult(TagResultKind.Created) { Tag = dto };
    }

    // ------------------------------------------------------------------ update

    public async Task<TagResult> UpdateAsync(Guid tagId, UpdateTagCommand command, string? ifMatch, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var tags = await db.Tags.Where(t => t.OwnerId == ownerId).ToListAsync(cancellationToken);
        var tag = tags.FirstOrDefault(t => t.Id == tagId);
        if (tag is null)
        {
            return new TagResult(TagResultKind.NotFound);
        }

        if (CheckPrecondition(ifMatch, tag.Version) is { } refused)
        {
            return refused;
        }

        var errors = new Dictionary<string, string[]>();
        var name = command.Name is null ? tag.Name : ValidateName(command.Name, errors);
        var color = command.Color ?? tag.Color;
        if (command.Color is not null)
        {
            ValidateColor(color, errors);
        }

        ValidateSortOrder(command.SortOrder, errors);

        var tree = new TagTree(tags.Select(ToNode));
        var parentId = command.HasParent ? command.ParentId : tag.ParentId;
        if (command.HasParent && command.ParentId is { } wanted)
        {
            if (!tree.Contains(wanted))
            {
                errors["parentId"] = ["The parent tag does not exist."];
            }
            else if (tree.IsSelfOrDescendant(wanted, tag.Id))
            {
                errors["parentId"] = ["A tag cannot be moved under itself or one of its own child tags."];
            }
            else if (tree.DepthOf(wanted) + tree.HeightOf(tag.Id) > TagRules.MaxDepth)
            {
                errors["parentId"] = [$"Tags can be nested {TagRules.MaxDepth} levels deep, counting the tags below this one."];
            }
        }

        if (errors.Count > 0)
        {
            return new TagResult(TagResultKind.ValidationFailed) { Errors = errors };
        }

        var normalized = TagRules.NormalizeName(name!);
        if ((normalized != tag.NormalizedName || parentId != tag.ParentId)
            && tags.Any(t => t.Id != tag.Id && t.ParentId == parentId && t.NormalizedName == normalized))
        {
            return new TagResult(TagResultKind.Conflict) { Detail = NameTaken };
        }

        var changed = name != tag.Name || parentId != tag.ParentId || color != tag.Color || (command.SortOrder is { } so && so != tag.SortOrder);
        if (!changed)
        {
            return new TagResult(TagResultKind.Ok) { Tag = ToDto(tag) }; // nothing to do: the version stays
        }

        tag.Name = name!;
        tag.NormalizedName = normalized;
        tag.ParentId = parentId;
        tag.Color = color;
        tag.SortOrder = command.SortOrder ?? tag.SortOrder;
        tag.UpdatedAt = clock.GetCurrentInstant();
        tag.Version += 1;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await ChangedUnderUsAsync(tagId, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            return new TagResult(TagResultKind.Conflict) { Detail = NameTaken };
        }

        return new TagResult(TagResultKind.Ok) { Tag = ToDto(tag) };
    }

    // ------------------------------------------------------------------ delete

    public async Task<TagResult> DeleteAsync(Guid tagId, string? ifMatch, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var tags = await db.Tags.Where(t => t.OwnerId == ownerId).ToListAsync(cancellationToken);
        var tag = tags.FirstOrDefault(t => t.Id == tagId);
        if (tag is null)
        {
            return new TagResult(TagResultKind.NotFound);
        }

        if (CheckPrecondition(ifMatch, tag.Version) is { } refused)
        {
            return refused;
        }

        // The children move up one level. That is only possible when none of them shares a name with a tag already there.
        var children = tags.Where(t => t.ParentId == tag.Id).ToList();
        var taken = tags.Where(t => t.ParentId == tag.ParentId && t.Id != tag.Id).Select(t => t.NormalizedName).ToHashSet(StringComparer.Ordinal);
        if (children.Any(c => taken.Contains(c.NormalizedName)))
        {
            return new TagResult(TagResultKind.Conflict)
            {
                Detail = "A tag below this one has the same name as a tag next to it. Rename or move that tag first, then delete this one.",
            };
        }

        var now = clock.GetCurrentInstant();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Every note that carried the tag has changed (its tag list), so its version moves and an old If-Match is stale.
            await db.Notes
                .Where(n => n.OwnerId == ownerId && db.NoteTags.Any(l => l.OwnerId == ownerId && l.NoteId == n.Id && l.TagId == tagId))
                .ExecuteUpdateAsync(set => set.SetProperty(n => n.Version, n => n.Version + 1).SetProperty(n => n.UpdatedAt, now), cancellationToken);

            foreach (var child in children)
            {
                child.ParentId = tag.ParentId;
                child.UpdatedAt = now;
                child.Version += 1;
            }

            db.Tags.Remove(tag); // the assignments go with it (cascade)
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await ChangedUnderUsAsync(tagId, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            return new TagResult(TagResultKind.Conflict) { Detail = NameTaken };
        }

        await audit.RecordAsync(AuditAction.TagDeleted, ownerId, cancellationToken);
        return new TagResult(TagResultKind.NoContent);
    }

    // ------------------------------------------------------------------ helpers

    private const string NameTaken = "A tag with this name already exists in that place.";

    private static TagResult Invalid(string field, string message) =>
        new(TagResultKind.ValidationFailed) { Errors = new Dictionary<string, string[]> { [field] = [message] } };

    private static string? ValidateName(string raw, Dictionary<string, string[]> errors)
    {
        var name = raw.Trim();
        if (name.Length == 0)
        {
            errors["name"] = ["Enter a name."];
            return null;
        }

        if (!NoteText.FitsIn(name, NoteLimits.TagNameMaxLength))
        {
            errors["name"] = [$"Use {NoteLimits.TagNameMaxLength} characters or fewer."];
            return null;
        }

        if (!NoteText.IsStorable(name) || name.Any(char.IsControl))
        {
            errors["name"] = ["A tag name cannot contain line breaks or control characters."];
            return null;
        }

        return name;
    }

    private static void ValidateColor(string color, Dictionary<string, string[]> errors)
    {
        if (!TagRules.IsValidColor(color))
        {
            errors["color"] = ["Use a colour like #1a2b3c."];
        }
    }

    private static void ValidateSortOrder(int? sortOrder, Dictionary<string, string[]> errors)
    {
        if (sortOrder is { } value && Math.Abs((long)value) > SortOrderLimit)
        {
            errors["sortOrder"] = [$"Use a number between -{SortOrderLimit} and {SortOrderLimit}."];
        }
    }

    private static TagNode ToNode(Tag tag) => new(tag.Id, tag.ParentId, tag.SortOrder, tag.NormalizedName);

    private static TagDto ToDto(Tag tag) => new(tag.Id, tag.Name, tag.ParentId, tag.Color, tag.SortOrder, tag.Version);

    private static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static TagResult? CheckPrecondition(string? ifMatch, long currentVersion) =>
        Preconditions.Check(ifMatch, currentVersion) switch
        {
            PreconditionOutcome.Missing => new TagResult(TagResultKind.PreconditionRequired),
            PreconditionOutcome.Malformed => new TagResult(TagResultKind.PreconditionMalformed),
            PreconditionOutcome.Stale => new TagResult(TagResultKind.PreconditionFailed) { CurrentVersion = currentVersion },
            _ => null,
        };

    private async Task<TagResult> ChangedUnderUsAsync(Guid tagId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var ownerId = owner.OwnerId;
        var current = await db.Tags.AsNoTracking().Where(t => t.OwnerId == ownerId && t.Id == tagId).Select(t => (long?)t.Version).FirstOrDefaultAsync(cancellationToken);
        return current is null
            ? new TagResult(TagResultKind.NotFound)
            : new TagResult(TagResultKind.PreconditionFailed) { CurrentVersion = current };
    }

    private async Task<TagResult?> ReplayOrConflictAsync(IdempotencyRequest? idempotency, CancellationToken cancellationToken)
    {
        if (idempotency is null)
        {
            return null;
        }

        var lookup = await idempotencyStore.FindAsync(idempotency.Method, idempotency.Route, idempotency.Key, idempotency.Fingerprint, cancellationToken);
        return lookup.Outcome switch
        {
            IdempotencyOutcome.Replay => new TagResult(TagResultKind.Replayed) { Replay = lookup.Response },
            IdempotencyOutcome.Conflict => new TagResult(TagResultKind.IdempotencyKeyReused),
            _ => null,
        };
    }

    private void Stage(IdempotencyRequest? idempotency, int status, TagDto dto)
    {
        if (idempotency is not null)
        {
            idempotencyStore.Stage(idempotency.Method, idempotency.Route, idempotency.Key, idempotency.Fingerprint, new StoredResponse(status, idempotency.Serialize(dto)));
        }
    }
}
