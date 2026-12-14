using Microsoft.EntityFrameworkCore;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>Result of comparing the migrations this build knows with those applied to the database.</summary>
/// <param name="Pending">Known to this build but not yet applied (run `migrate`).</param>
/// <param name="Unknown">Applied to the database but unknown to this build (database is newer than the app).</param>
public sealed record SchemaStatus(IReadOnlyList<string> Pending, IReadOnlyList<string> Unknown)
{
    public bool IsCompatible => Pending.Count == 0 && Unknown.Count == 0;

    public static async Task<SchemaStatus> GetAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var pending = known.Except(applied).Order(StringComparer.Ordinal).ToList();
        var unknown = applied.Except(known).Order(StringComparer.Ordinal).ToList();
        return new SchemaStatus(pending, unknown);
    }
}
