using CaptureHub.Application.Api;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Security;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CaptureHub.Infrastructure.Security;

/// <summary>
/// Idempotency records, always for the current owner. Lookups carry an explicit owner predicate in addition to the context's
/// query filter. A record that has expired is treated as absent and deleted straight away (it is not part of any pending
/// change), so staging a new record under the same key cannot collide with it.
/// </summary>
internal sealed class IdempotencyStore(AppDbContext db, IOwnerContext owner, IClock clock) : IIdempotencyStore
{
    public async Task<IdempotencyLookup> FindAsync(string method, string route, string key, string fingerprint, CancellationToken cancellationToken)
    {
        var ownerId = owner.OwnerId;
        var record = await db.IdempotencyRecords
            .AsNoTracking()
            .Where(r => r.OwnerId == ownerId && r.Method == method && r.Route == route && r.Key == key)
            .SingleOrDefaultAsync(cancellationToken);
        if (record is null)
        {
            return new IdempotencyLookup(IdempotencyOutcome.Miss);
        }

        if (record.ExpiresAt <= clock.GetCurrentInstant())
        {
            await db.IdempotencyRecords
                .Where(r => r.OwnerId == ownerId && r.Method == method && r.Route == route && r.Key == key && r.ExpiresAt <= clock.GetCurrentInstant())
                .ExecuteDeleteAsync(cancellationToken);
            return new IdempotencyLookup(IdempotencyOutcome.Miss);
        }

        return string.Equals(record.Fingerprint, fingerprint, StringComparison.Ordinal)
            ? new IdempotencyLookup(IdempotencyOutcome.Replay, new StoredResponse(record.ResponseStatus, record.Response))
            : new IdempotencyLookup(IdempotencyOutcome.Conflict);
    }

    public void Stage(string method, string route, string key, string fingerprint, StoredResponse response)
    {
        var now = clock.GetCurrentInstant();
        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            OwnerId = owner.OwnerId,
            Method = method,
            Route = route,
            Key = key,
            Fingerprint = fingerprint,
            ResponseStatus = response.Status,
            Response = response.Body,
            CreatedAt = now,
            ExpiresAt = now + Duration.FromTimeSpan(IdempotencyRules.Retention),
        });
    }
}
