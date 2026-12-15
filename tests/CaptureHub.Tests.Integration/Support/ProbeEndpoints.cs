using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Notes;
using CaptureHub.Host.Api;
using CaptureHub.Host.Http;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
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
/// feature code will be, except <c>getPreferences</c> and the <c>/__probe/forgetful</c> route (outside the API base, so the catalog-bypass guard still holds), which deliberately carry no owner
/// predicate so the tests prove the context's query filter holds on its own. Each task replaces the probes of the operations it
/// builds with the real handlers (T04 did this for notes, T05 for tags); the isolation walker then covers the real ones. A probe
/// must be removed when its operation gets a real handler, or the route would be registered twice. The forgetful route is not a
/// contract operation, so it outlives every task.
/// </summary>
public sealed class ProbeEndpoints : IEndpointModule
{
    public static readonly IReadOnlyList<string> Operations =
        ["deleteChecklistItem", "getPreferences", "listTokens"];

    public void Map(IEndpointRouteBuilder endpoints)
    {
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

        // A handler written by someone who forgot the owner predicate everywhere. Real notes and tags are still invisible to the
        // wrong owner because the context's query filter applies on its own (ADR-027, layer 3).
        endpoints.MapGet("/__probe/forgetful", async (AppDbContext db) =>
            Results.Json(new
            {
                notes = await db.Notes.AsNoTracking().Select(n => new { n.Id, n.Title }).ToListAsync(),
                tags = await db.Tags.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(),
            }));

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
