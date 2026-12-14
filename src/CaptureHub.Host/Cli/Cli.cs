using CaptureHub.Host.Configuration;
using CaptureHub.Infrastructure;
using CaptureHub.Infrastructure.Persistence;
using CaptureHub.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CaptureHub.Host.Cli;

/// <summary>
/// Operator verbs run as `docker compose run --rm app &lt;verb&gt;`. Secrets are only ever read from stdin or files,
/// never from arguments. Returns null when the arguments are not a CLI verb (normal web start).
/// </summary>
public static class Cli
{
    public static async Task<int?> TryRunAsync(string[] args, IReadOnlyDictionary<string, string?>? configurationOverrides = null)
    {
        if (args.Length == 0)
        {
            return null;
        }

        switch (args[0])
        {
            case "migrate":
                return await RunWithHostAsync(args, configurationOverrides, MigrateAsync);
            default:
                return null;
        }
    }

    private static async Task<int> RunWithHostAsync(string[] args, IReadOnlyDictionary<string, string?>? configurationOverrides, Func<IServiceProvider, Task<int>> command)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(args);
        if (configurationOverrides is not null)
        {
            builder.Configuration.AddInMemoryCollection(configurationOverrides);
        }

        var environmentIsProduction = builder.Environment.IsProduction();
        var settings = AppSettings.Load(builder.Configuration, environmentIsProduction);
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Services.AddSingleton(settings);
        builder.Services.AddInfrastructure(settings.ResolveConnectionString(), new DataRoot(settings.DataRoot));
        using var host = builder.Build();
        return await command(host.Services);
    }

    /// <summary>Applies pending migrations. Idempotent: a second run applies nothing.</summary>
    private static async Task<int> MigrateAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var before = await SchemaStatus.GetAsync(db, CancellationToken.None);
        if (before.Unknown.Count > 0)
        {
            Console.Error.WriteLine($"Refusing to migrate: the database has {before.Unknown.Count} migration(s) this build does not know (database is newer than the app).");
            return 1;
        }

        await db.Database.MigrateAsync();
        Console.WriteLine($"Migrations applied: {before.Pending.Count}. Schema is current.");
        return 0;
    }
}
