using CaptureHub.Application.Health;
using Microsoft.Extensions.DependencyInjection;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>Ready only when the database is reachable and the schema is exactly the one this build expects.</summary>
public sealed class DatabaseReadinessCheck(IServiceScopeFactory scopes) : IReadinessCheck
{
    public string Name => "database";

    public async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var status = await SchemaStatus.GetAsync(db, cancellationToken);
        return status.IsCompatible;
    }
}
