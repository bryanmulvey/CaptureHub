using CaptureHub.Application.Notes;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace CaptureHub.Infrastructure.Jobs;

/// <summary>
/// The periodic housekeeping job (Hangfire recurring job <see cref="JobId"/>). It is public with a public method because
/// Hangfire stores the method reference and resolves the class from the container for each run. It removes expired trash and
/// expired idempotency records; each pass is bounded, so a large backlog is worked off over several runs instead of one
/// long transaction. Log lines carry counts only.
/// </summary>
public sealed class MaintenanceJobs(ITrashRetention retention, AppDbContext db, IClock clock, ILogger<MaintenanceJobs> logger)
{
    public const string JobId = "maintenance";

    internal const int BatchSize = 100;
    internal const int MaxBatchesPerRun = 50;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var notes = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var removed = await retention.PurgeExpiredAsync(BatchSize, cancellationToken);
            notes += removed;
            if (removed < BatchSize)
            {
                break;
            }
        }

        // Cross-owner by design: expiry is a property of the record, not of an owner. Only expired rows are touched.
        var now = clock.GetCurrentInstant();
        var keys = await db.IdempotencyRecords.IgnoreQueryFilters().Where(r => r.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

        logger.LogInformation("maintenance finished: {Notes} notes purged, {Keys} idempotency records expired", notes, keys);
    }
}
