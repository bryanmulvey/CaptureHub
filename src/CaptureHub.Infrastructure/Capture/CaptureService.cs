using System.Text.Json;
using CaptureHub.Application.Capture;
using CaptureHub.Application.Notes;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Capture;
using CaptureHub.Domain.Notes;
using CaptureHub.Domain.Security;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NodaTime;

namespace CaptureHub.Infrastructure.Capture;

/// <summary>
/// Universal capture (T06). One submission becomes one note, its tags and a ledger row in a single transaction, so a capture is
/// all or nothing. The ledger row is the durable dedup record (spec 05/06): its key is the owner and the client mutation ID, it
/// stores the original result for as long as the owner exists, and a unique key makes two concurrent identical requests commit
/// exactly one note.
/// <para>
/// The order is fixed by the spec: dedup lookup (same content replays the original result, different content is 409), then
/// validation, then deterministic parsing, then tags, then one commit. Rules (T09) will run between parsing and the commit.
/// </para>
/// </summary>
internal sealed class CaptureService(AppDbContext db, IOwnerContext owner, IClock clock) : ICaptureService
{
    private const int MaxAttempts = 3;

    private static readonly JsonSerializerOptions ResultJson = new(JsonSerializerDefaults.Web);

    public async Task<CaptureResponse> CaptureAsync(CaptureCommand command, CancellationToken cancellationToken)
    {
        var fingerprint = CaptureFingerprint.Compute(command);
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                return await TryCaptureAsync(command, fingerprint, cancellationToken);
            }
            catch (DbUpdateException exception) when (IsRetryable(exception))
            {
                // A concurrent request won a race: the same mutation ID (then the next attempt replays its result), the same new
                // hashtag (then the next attempt finds the tag), or a tag deleted since it was checked (then the next attempt
                // answers 422). Nothing of this attempt was committed.
                db.ChangeTracker.Clear();
            }
        }

        return new CaptureResponse(CaptureResponseKind.Contended);
    }

    public async Task<CaptureResponse> GetResultAsync(Guid clientMutationId, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var entry = await db.CaptureLedger.AsNoTracking().FirstOrDefaultAsync(e => e.OwnerId == ownerId && e.ClientMutationId == clientMutationId, cancellationToken);
        if (entry is null)
        {
            return new CaptureResponse(CaptureResponseKind.NotFound);
        }

        var result = Read(entry);
        return new CaptureResponse(CaptureResponseKind.Ok) { Result = result, NoteVersion = await CurrentVersionAsync(ownerId, result.NoteId, cancellationToken) };
    }

    /// <summary>The note's version now, or null when it was purged. The stored result keeps the version it had when it was captured.</summary>
    private Task<long?> CurrentVersionAsync(Guid ownerId, Guid noteId, CancellationToken cancellationToken) =>
        db.Notes.AsNoTracking()
            .Where(n => n.OwnerId == ownerId && n.Id == noteId)
            .Select(n => (long?)n.Version)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<CaptureResponse> TryCaptureAsync(CaptureCommand command, string fingerprint, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;

        // 0. Authority first, before any lookup, so a caller without the scope learns nothing about what exists (spec 08).
        if (command.TagIds is { Count: > 0 } && !command.CanReadTags)
        {
            return new CaptureResponse(CaptureResponseKind.InsufficientScope);
        }

        // 1. Dedup comes before everything else: a committed request is answered from the ledger even if it would not be accepted now.
        var existing = await db.CaptureLedger.AsNoTracking().FirstOrDefaultAsync(e => e.OwnerId == ownerId && e.ClientMutationId == command.ClientMutationId, cancellationToken);
        if (existing is not null)
        {
            if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                return new CaptureResponse(CaptureResponseKind.MutationIdReused);
            }

            var original = Read(existing);
            return new CaptureResponse(CaptureResponseKind.Replayed) { Result = original, NoteVersion = await CurrentVersionAsync(ownerId, original.NoteId, cancellationToken) };
        }

        // 2. Validation.
        var errors = new Dictionary<string, string[]>();
        var title = NoteText.NormalizeTitle(command.Title);
        var url = string.IsNullOrWhiteSpace(command.Url) ? null : command.Url.Trim();
        Validate(command, title, url, errors);
        var explicitTags = await ResolveExplicitTagsAsync(ownerId, command.TagIds, errors, cancellationToken);
        if (errors.Count > 0)
        {
            return new CaptureResponse(CaptureResponseKind.ValidationFailed) { Errors = errors };
        }

        // 3. Deterministic parsing. Only `auto` recognises commands and hashtags; `note` stores the text as plain text.
        var parsed = CaptureParser.Parse(command.Text, recognizeCommands: command.Intent == CaptureIntents.Auto);
        var warnings = parsed.Warnings.Select(w => new CaptureWarningDto(w.Code, w.Message)).ToList();

        // 4. Tags: explicit ones as given, then each hashtag resolved to an existing top-level tag or a new one.
        var now = clock.GetCurrentInstant();
        var plan = await PlanHashtagsAsync(ownerId, parsed, explicitTags, command.CanCreateTags, now, cancellationToken);
        if (plan.LimitReached)
        {
            warnings.Add(new CaptureWarningDto(CaptureWarningCodes.TagLimitReached, "Some hashtags were not turned into tags because a tag limit was reached. They stay in the text."));
        }

        if (plan.CreationDenied)
        {
            warnings.Add(new CaptureWarningDto(CaptureWarningCodes.TagNotCreated, "Some hashtags name tags that do not exist, and this credential may not create tags. They stay in the text."));
        }

        // 5. The body: the parsed text without the hashtags that became tags (and without the pin command). A capture that is
        //    nothing but hashtags keeps them as its text, so the note is never blank.
        var body = parsed.BuildBody(plan.AppliedNames);
        if (body.Length == 0 && title is null && url is null)
        {
            body = parsed.BuildBody(new HashSet<string>());
        }

        if (url is not null && !body.Contains(url, StringComparison.Ordinal))
        {
            body = body.Length == 0 ? url : body + "\n\n" + url; // appended after parsing, so a link's own #fragment is never read as a tag
        }

        if (!NoteText.FitsIn(body, CaptureLimits.TextMaxLength))
        {
            return new CaptureResponse(CaptureResponseKind.ValidationFailed) { Errors = new Dictionary<string, string[]> { ["text"] = ["The text and the link together are too long."] } };
        }

        // 6. One commit: the note, its tags, any new tags and the ledger row.
        var note = new Note
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Type = NoteType.Note,
            Title = title,
            Body = body,
            OriginalText = string.IsNullOrEmpty(command.Text) ? null : command.Text, // exactly as submitted
            Source = command.Source,
            Status = NoteStatus.Active,
            Pinned = parsed.Pin,
            CreatedAt = now,
            UpdatedAt = now,
            ManualRank = -(now.ToUnixTimeTicks() / 10),
            Version = 1,
        };
        db.Notes.Add(note);
        foreach (var tag in plan.NewTags)
        {
            db.Tags.Add(tag);
        }

        foreach (var (tagId, origin) in plan.Assignments)
        {
            db.NoteTags.Add(new NoteTag { OwnerId = ownerId, NoteId = note.Id, TagId = tagId, CreatedAt = now, Origin = origin });
        }

        var result = new CaptureResultDto(note.Id, null, null, note.Version, CaptureOutcomes.Note, [], warnings);
        db.CaptureLedger.Add(new CaptureLedgerEntry
        {
            OwnerId = ownerId,
            ClientMutationId = command.ClientMutationId,
            Fingerprint = fingerprint,
            Result = JsonSerializer.Serialize(result, ResultJson),
            CreatedAt = now,
        });

        await db.SaveChangesAsync(cancellationToken);
        return new CaptureResponse(CaptureResponseKind.Created) { Result = result };
    }

    // ------------------------------------------------------------------ validation

    private static void Validate(CaptureCommand command, string? title, string? url, Dictionary<string, string[]> errors)
    {
        if (!CaptureIntents.All.Contains(command.Intent))
        {
            errors["intent"] = ["Choose auto, note, checklist or reminder."];
        }
        else if (command.Intent == CaptureIntents.Checklist || command.Items is { Count: > 0 })
        {
            // Checklist capture arrives with T08; until then it is refused rather than half-implemented.
            errors[command.Intent == CaptureIntents.Checklist ? "intent" : "items"] = ["Checklists are not available yet."];
        }
        else if (command.Intent == CaptureIntents.Reminder || command.HasReminder)
        {
            errors[command.Intent == CaptureIntents.Reminder ? "intent" : "reminder"] = ["Reminders are not available yet."];
        }

        var text = command.Text ?? string.Empty;
        if (!NoteText.IsStorable(text))
        {
            errors["text"] = ["The text contains a character that cannot be stored."];
        }
        else if (!NoteText.FitsIn(text, CaptureLimits.TextMaxLength))
        {
            errors["text"] = [$"Use at most {CaptureLimits.TextMaxLength.ToString(System.Globalization.CultureInfo.InvariantCulture)} characters."];
        }

        if (title is not null)
        {
            if (!NoteText.IsStorable(title))
            {
                errors["title"] = ["The title contains a character that cannot be stored."];
            }
            else if (!NoteText.FitsIn(title, CaptureLimits.TitleMaxLength))
            {
                errors["title"] = [$"Use at most {CaptureLimits.TitleMaxLength.ToString(System.Globalization.CultureInfo.InvariantCulture)} characters."];
            }
        }

        if (url is not null && !IsAcceptableUrl(url))
        {
            errors["url"] = ["Enter a web address that starts with http:// or https://."];
        }

        if (errors.Count == 0 && NoteText.IsBlank(text) && title is null && url is null)
        {
            errors["text"] = ["Enter some text, a title or a link."];
        }
    }

    /// <summary>An absolute http or https address with no whitespace or control characters. It is stored, never requested.</summary>
    internal static bool IsAcceptableUrl(string url) =>
        url.Length <= CaptureLimits.UrlMaxLength
        && NoteText.IsStorable(url)
        && url.All(c => !char.IsWhiteSpace(c) && !char.IsControl(c))
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && uri.Host.Length > 0;

    private async Task<List<Tag>> ResolveExplicitTagsAsync(Guid ownerId, IReadOnlyList<Guid>? tagIds, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (tagIds is null or { Count: 0 })
        {
            return [];
        }

        if (tagIds.Count > CaptureLimits.MaxTagsPerCapture || tagIds.Distinct().Count() != tagIds.Count)
        {
            errors["tagIds"] = [$"Send at most {CaptureLimits.MaxTagsPerCapture.ToString(System.Globalization.CultureInfo.InvariantCulture)} different tags."];
            return [];
        }

        var found = await db.Tags.AsNoTracking().Where(t => t.OwnerId == ownerId && tagIds.Contains(t.Id)).ToListAsync(cancellationToken);
        if (found.Count != tagIds.Count)
        {
            errors["tagIds"] = ["One or more tags do not exist."]; // the same words for a missing tag and another owner's
            return [];
        }

        return found;
    }

    // ------------------------------------------------------------------ hashtags

    private sealed record HashtagPlan(
        IReadOnlySet<string> AppliedNames,
        IReadOnlyList<(Guid TagId, string Origin)> Assignments,
        IReadOnlyList<Tag> NewTags,
        bool LimitReached,
        bool CreationDenied);

    /// <summary>
    /// Turns the parsed hashtags into assignments. A hashtag names a top-level tag (spec 05): an existing one is reused, a missing
    /// one is created, and a tag that is also chosen explicitly stays a manual assignment. When a limit would be passed (100 tags
    /// on the note, 500 tags for the owner) the remaining hashtags are not applied and stay in the text.
    /// </summary>
    private async Task<HashtagPlan> PlanHashtagsAsync(Guid ownerId, ParsedCapture parsed, List<Tag> explicitTags, bool canCreate, Instant now, CancellationToken cancellationToken)
    {
        var assignments = explicitTags.Select(t => (t.Id, NoteTagOrigin.Manual)).ToList();
        var applied = new HashSet<string>(StringComparer.Ordinal);
        var newTags = new List<Tag>();
        if (parsed.Hashtags.Count == 0)
        {
            return new HashtagPlan(applied, assignments, newTags, false, false);
        }

        var owned = await db.Tags.AsNoTracking().Where(t => t.OwnerId == ownerId).Select(t => new { t.Id, t.ParentId, t.NormalizedName, t.SortOrder }).ToListAsync(cancellationToken);
        var roots = owned.Where(t => t.ParentId is null).ToDictionary(t => t.NormalizedName, t => t.Id, StringComparer.Ordinal);
        var rootOrders = owned.Where(t => t.ParentId is null).Select(t => t.SortOrder).ToList();
        var nextOrder = rootOrders.Count == 0 ? 0 : rootOrders.Max() + 1; // the tag API's rule: after the last sibling, 0 for the first
        var ownerCapacity = TagRules.MaxTagsPerOwner - owned.Count;
        var limitReached = false;
        var creationDenied = false;

        foreach (var token in parsed.Hashtags)
        {
            var name = token.NormalizedName;
            if (applied.Contains(name))
            {
                continue; // the same tag again: it is applied once, and every occurrence leaves the text
            }

            if (roots.TryGetValue(name, out var existingId))
            {
                if (assignments.Any(a => a.Item1 == existingId))
                {
                    applied.Add(name); // also chosen explicitly: stays manual
                }
                else if (assignments.Count < CaptureLimits.MaxTagsPerCapture)
                {
                    assignments.Add((existingId, NoteTagOrigin.Hashtag));
                    applied.Add(name);
                }
                else
                {
                    limitReached = true;
                }

                continue;
            }

            if (!canCreate)
            {
                creationDenied = true; // a new tag is a write to the owner's tag set; without tags:write the hashtag stays plain text
                continue;
            }

            if (assignments.Count >= CaptureLimits.MaxTagsPerCapture || ownerCapacity <= 0)
            {
                limitReached = true;
                continue;
            }

            var tag = new Tag
            {
                Id = Guid.NewGuid(),
                OwnerId = ownerId,
                Name = token.Name,
                NormalizedName = name,
                ParentId = null,
                Color = TagRules.DefaultColor,
                SortOrder = nextOrder++,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 1,
            };
            newTags.Add(tag);
            roots[name] = tag.Id;
            assignments.Add((tag.Id, NoteTagOrigin.Hashtag));
            applied.Add(name);
            ownerCapacity--;
        }

        return new HashtagPlan(applied, assignments, newTags, limitReached, creationDenied);
    }

    // ------------------------------------------------------------------ ledger

    private static CaptureResultDto Read(CaptureLedgerEntry entry) =>
        JsonSerializer.Deserialize<CaptureResultDto>(entry.Result, ResultJson) ?? throw new InvalidOperationException("The stored capture result is not readable.");

    /// <summary>A unique violation (same mutation ID, same new tag) or a foreign-key violation (a tag deleted meanwhile): worth one more look at the current state.</summary>
    private static bool IsRetryable(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation };
}
