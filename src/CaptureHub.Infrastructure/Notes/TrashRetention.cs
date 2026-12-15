using CaptureHub.Application.Auditing;
using CaptureHub.Application.Notes;
using CaptureHub.Domain.Notes;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CaptureHub.Infrastructure.Notes;

/// <summary>
/// Removes notes whose time in the trash is over (30 days unless <c>TRASH_RETENTION_DAYS</c> says otherwise, spec 05). It works for every owner, so it is the one place besides
/// authentication that reads across owners: it says so with <c>IgnoreQueryFilters</c>, selects only trashed notes past the
/// cutoff, and deletes whole notes by ID. A note restored after the scan was taken is no longer trashed and is left alone
/// because the delete repeats the status and age conditions.
/// </summary>
internal sealed class TrashRetention(AppDbContext db, IClock clock, IAuditLog audit, TrashRetentionOptions options) : ITrashRetention
{
    public async Task<int> PurgeExpiredAsync(int batchSize, CancellationToken cancellationToken)
    {
        if (batchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        }

        var cutoff = clock.GetCurrentInstant() - options.Retention;
        var expired = await db.Notes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(n => n.Status == NoteStatus.Trash && n.TrashedAt != null && n.TrashedAt <= cutoff)
            .OrderBy(n => n.TrashedAt).ThenBy(n => n.Id)
            .Take(batchSize)
            .Select(n => new { n.Id, n.OwnerId })
            .ToListAsync(cancellationToken);

        var removed = 0;
        foreach (var note in expired)
        {
            var id = note.Id;
            var deleted = await db.Notes
                .IgnoreQueryFilters()
                .Where(n => n.Id == id && n.OwnerId == note.OwnerId && n.Status == NoteStatus.Trash && n.TrashedAt != null && n.TrashedAt <= cutoff)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted == 1)
            {
                removed++;
                await audit.RecordAsync(AuditAction.NotePurgedByRetention, note.OwnerId, cancellationToken);
            }
        }

        return removed;
    }
}
