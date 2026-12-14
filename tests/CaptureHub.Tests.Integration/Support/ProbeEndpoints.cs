using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Notes;
using CaptureHub.Host.Api;
using CaptureHub.Host.Http;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CaptureHub.Tests.Integration.Support;

/// <summary>Counts how often each probe handler ran, to prove a rejected request never reached its handler.</summary>
public sealed class ProbeLog
{
    private readonly ConcurrentQueue<string> _hits = new();

    public void Hit(string operationId) => _hits.Enqueue(operationId);

    public int Count(string operationId) => _hits.Count(h => h == operationId);
}

/// <summary>
/// Test-only handlers mounted under real contract operation IDs, so the T03 pipeline (authentication, scopes, CSRF, owner
/// context, preconditions, idempotency) is exercised end to end before the real features exist. They are written the way
/// feature code will be, except <c>getNote</c>, <c>listNotes</c>, <c>listTags</c> and <c>getPreferences</c>, which deliberately
/// carry no owner predicate so the tests prove the context's query filter holds on its own.
/// Each later task replaces a probe with the real handler; the isolation walker then covers the real one.
/// </summary>
public sealed class ProbeEndpoints : IEndpointModule
{
    public static readonly IReadOnlyList<string> Operations =
        ["getNote", "listNotes", "createNote", "archiveNote", "deleteChecklistItem", "listTags", "deleteTag", "getPreferences", "listTokens"];

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapOperation("listNotes", async (ProbeLog log, AppDbContext db) =>
        {
            log.Hit("listNotes");
            var notes = await db.Notes.AsNoTracking().OrderBy(n => n.CreatedAt).Select(n => new { n.Id, n.Title }).ToListAsync();
            return Results.Json(new { items = notes });
        });

        endpoints.MapOperation("getNote", async (Guid noteId, ProbeLog log, AppDbContext db, HttpContext http) =>
        {
            log.Hit("getNote");
            var note = await db.Notes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == noteId);
            if (note is null)
            {
                return Problems.Create(http, ProblemCodes.NotFound);
            }

            http.Response.Headers.ETag = Preconditions.FormatETag(note.Version);
            return Results.Json(new { note.Id, note.Title, note.Body, note.Status, note.Version });
        });

        endpoints.MapOperation("createNote", async (ProbeLog log, AppDbContext db, IOwnerContext owner, IIdempotencyStore store, IClock clock, HttpContext http) =>
        {
            log.Hit("createNote");
            var raw = await new StreamReader(http.Request.Body, Encoding.UTF8).ReadToEndAsync();
            var key = http.Request.Headers["Idempotency-Key"].FirstOrDefault();
            var route = http.Request.Path.Value!;
            string? fingerprint = null;
            if (key is not null)
            {
                if (!IdempotencyRules.IsValidKey(key))
                {
                    return Problems.Create(http, ProblemCodes.ValidationFailed);
                }

                fingerprint = IdempotencyFingerprint.Compute("POST", route, raw);
                var existing = await store.FindAsync("POST", route, key, fingerprint, http.RequestAborted);
                if (existing.Outcome == IdempotencyOutcome.Conflict)
                {
                    return Problems.Create(http, ProblemCodes.IdempotencyKeyReused);
                }

                if (existing.Outcome == IdempotencyOutcome.Replay)
                {
                    return Results.Text(existing.Response!.Body, "application/json", statusCode: existing.Response.Status);
                }
            }

            using var json = JsonDocument.Parse(raw);
            var now = clock.GetCurrentInstant();
            var note = new Note
            {
                Id = Guid.NewGuid(),
                OwnerId = owner.OwnerId, // always the authenticated owner
                Title = json.RootElement.GetProperty("title").GetString(),
                Body = json.RootElement.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Notes.Add(note);
            var responseBody = JsonSerializer.Serialize(new { note.Id, note.Version }, JsonSerializerOptions.Web);
            if (key is not null)
            {
                store.Stage("POST", route, key, fingerprint!, new StoredResponse(StatusCodes.Status201Created, responseBody));
            }

            try
            {
                await db.SaveChangesAsync(http.RequestAborted); // the note and its idempotency record commit together
            }
            catch (DbUpdateException) when (key is not null)
            {
                // A concurrent request with the same key won the race; its response is the answer.
                db.ChangeTracker.Clear();
                var winner = await store.FindAsync("POST", route, key, fingerprint!, http.RequestAborted);
                return winner.Outcome == IdempotencyOutcome.Replay
                    ? Results.Text(winner.Response!.Body, "application/json", statusCode: winner.Response.Status)
                    : Problems.Create(http, ProblemCodes.IdempotencyKeyReused);
            }

            http.Response.Headers.ETag = Preconditions.FormatETag(note.Version);
            http.Response.Headers.Location = $"{OperationCatalog.BasePath}/notes/{note.Id}";
            return Results.Text(responseBody, "application/json", statusCode: StatusCodes.Status201Created);
        });

        endpoints.MapOperation("archiveNote", async (Guid noteId, ProbeLog log, AppDbContext db, IOwnerContext owner, IIdempotencyStore store, IClock clock, HttpContext http) =>
        {
            log.Hit("archiveNote");
            var key = http.Request.Headers["Idempotency-Key"].FirstOrDefault();
            var route = http.Request.Path.Value!;
            var fingerprint = IdempotencyFingerprint.Compute("POST", route, null);

            // Order that features follow: owner-scoped lookup, replay, precondition, change.
            var note = await db.Notes.FirstOrDefaultAsync(n => n.OwnerId == owner.OwnerId && n.Id == noteId);
            if (note is null)
            {
                return Problems.Create(http, ProblemCodes.NotFound);
            }

            if (key is not null)
            {
                var existing = await store.FindAsync("POST", route, key, fingerprint, http.RequestAborted);
                if (existing.Outcome == IdempotencyOutcome.Conflict)
                {
                    return Problems.Create(http, ProblemCodes.IdempotencyKeyReused);
                }

                if (existing.Outcome == IdempotencyOutcome.Replay)
                {
                    return Results.Text(existing.Response!.Body, "application/json", statusCode: existing.Response.Status);
                }
            }

            switch (Preconditions.Check(http.Request.Headers.IfMatch.FirstOrDefault(), note.Version))
            {
                case PreconditionOutcome.Missing:
                    return Problems.Create(http, ProblemCodes.PreconditionRequired);
                case PreconditionOutcome.Malformed:
                    return Problems.Create(http, ProblemCodes.InvalidRequest);
                case PreconditionOutcome.Stale:
                    http.Response.Headers.ETag = Preconditions.FormatETag(note.Version);
                    return Problems.Create(http, ProblemCodes.PreconditionFailed);
            }

            note.Status = NoteStatus.Archived;
            note.ArchivedAt = clock.GetCurrentInstant();
            note.Version++;
            var responseBody = JsonSerializer.Serialize(new { note.Id, note.Status, note.Version }, JsonSerializerOptions.Web);
            if (key is not null)
            {
                store.Stage("POST", route, key, fingerprint, new StoredResponse(StatusCodes.Status200OK, responseBody));
            }

            await db.SaveChangesAsync(http.RequestAborted);
            http.Response.Headers.ETag = Preconditions.FormatETag(note.Version);
            return Results.Text(responseBody, "application/json");
        });

        endpoints.MapOperation("deleteChecklistItem", async (Guid noteId, Guid itemId, ProbeLog log, AppDbContext db, IOwnerContext owner, HttpContext http) =>
        {
            log.Hit("deleteChecklistItem");
            // The item must belong to this note and this owner; a foreign note or item is simply not found.
            var note = await db.Notes.FirstOrDefaultAsync(n => n.OwnerId == owner.OwnerId && n.Id == noteId);
            var item = note is null ? null : await db.ChecklistItems.FirstOrDefaultAsync(i => i.OwnerId == owner.OwnerId && i.NoteId == noteId && i.Id == itemId);
            if (note is null || item is null)
            {
                return Problems.Create(http, ProblemCodes.NotFound);
            }

            switch (Preconditions.Check(http.Request.Headers.IfMatch.FirstOrDefault(), note.Version))
            {
                case PreconditionOutcome.Missing:
                    return Problems.Create(http, ProblemCodes.PreconditionRequired);
                case PreconditionOutcome.Malformed:
                    return Problems.Create(http, ProblemCodes.InvalidRequest);
                case PreconditionOutcome.Stale:
                    return Problems.Create(http, ProblemCodes.PreconditionFailed);
            }

            db.ChecklistItems.Remove(item);
            note.Version++;
            await db.SaveChangesAsync(http.RequestAborted);
            http.Response.Headers.ETag = Preconditions.FormatETag(note.Version);
            return Results.NoContent();
        });

        endpoints.MapOperation("listTags", async (ProbeLog log, AppDbContext db) =>
        {
            log.Hit("listTags");
            var tags = await db.Tags.AsNoTracking().OrderBy(t => t.Name).Select(t => new { t.Id, t.Name }).ToListAsync();
            return Results.Json(new { items = tags });
        });

        endpoints.MapOperation("deleteTag", async (Guid tagId, ProbeLog log, AppDbContext db, IOwnerContext owner, HttpContext http) =>
        {
            log.Hit("deleteTag");
            var tag = await db.Tags.FirstOrDefaultAsync(t => t.OwnerId == owner.OwnerId && t.Id == tagId);
            if (tag is null)
            {
                return Problems.Create(http, ProblemCodes.NotFound);
            }

            switch (Preconditions.Check(http.Request.Headers.IfMatch.FirstOrDefault(), tag.Version))
            {
                case PreconditionOutcome.Missing:
                    return Problems.Create(http, ProblemCodes.PreconditionRequired);
                case PreconditionOutcome.Malformed:
                    return Problems.Create(http, ProblemCodes.InvalidRequest);
                case PreconditionOutcome.Stale:
                    return Problems.Create(http, ProblemCodes.PreconditionFailed);
            }

            db.Tags.Remove(tag);
            await db.SaveChangesAsync(http.RequestAborted);
            return Results.NoContent();
        });

        endpoints.MapOperation("getPreferences", async (ProbeLog log, AppDbContext db) =>
        {
            log.Hit("getPreferences");
            var preferences = await db.Preferences.AsNoTracking().SingleAsync();
            return Results.Json(new { preferences.Timezone, preferences.Theme, preferences.Version });
        });

        endpoints.MapOperation("listTokens", (ProbeLog log) =>
        {
            log.Hit("listTokens");
            return Results.Json(new { items = Array.Empty<object>() });
        });
    }
}
