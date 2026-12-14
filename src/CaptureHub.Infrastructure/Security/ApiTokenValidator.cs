using System.Security.Cryptography;
using CaptureHub.Application.Security;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CaptureHub.Infrastructure.Security;

/// <summary>
/// Looks a presented token up by its public prefix and compares the hash of its secret in constant time. This runs before
/// any owner is known, so it reads tokens across owners on purpose (<c>IgnoreQueryFilters</c>) and returns the owner the
/// token belongs to; every later query is scoped to that owner.
/// </summary>
internal sealed class ApiTokenValidator(AppDbContext db, IClock clock) : IApiTokenValidator
{
    /// <summary>Last-used time is recorded at most this often, so a busy script does not turn every read into a write.</summary>
    private static readonly Duration LastUsedGranularity = Duration.FromMinutes(5);

    private static readonly byte[] NoHash = new byte[32];

    public async Task<ApiTokenIdentity?> ValidateAsync(string presentedToken, CancellationToken cancellationToken)
    {
        if (!ApiTokenFormat.TryParse(presentedToken, out var prefix, out var secret))
        {
            return null;
        }

        var token = await db.ApiTokens
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.Prefix == prefix)
            .Select(t => new { t.Id, t.OwnerId, t.Hash, t.Scopes, t.ExpiresAt, t.RevokedAt })
            .SingleOrDefaultAsync(cancellationToken);

        // Compare even when the prefix is unknown so response time does not reveal which prefixes exist.
        var matches = CryptographicOperations.FixedTimeEquals(ApiTokenFormat.Hash(secret), token?.Hash ?? NoHash);
        var now = clock.GetCurrentInstant();
        if (token is null || !matches || token.RevokedAt is not null || (token.ExpiresAt is { } expires && expires <= now))
        {
            return null;
        }

        var staleBefore = now - LastUsedGranularity;
        await db.ApiTokens
            .IgnoreQueryFilters()
            .Where(t => t.Id == token.Id && (t.LastUsedAt == null || t.LastUsedAt < staleBefore))
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.LastUsedAt, now), cancellationToken);

        return new ApiTokenIdentity(token.Id, token.OwnerId, token.Scopes.ToHashSet(StringComparer.Ordinal));
    }
}
