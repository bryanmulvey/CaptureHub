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
    public static async Task<int?> TryRunAsync(
        string[] args,
        IReadOnlyDictionary<string, string?>? configurationOverrides = null,
        TextReader? stdin = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null)
    {
        if (args.Length == 0)
        {
            return null;
        }

        switch (args[0])
        {
            case "migrate":
                return await RunWithHostAsync(args, configurationOverrides, MigrateAsync);
            case "healthcheck":
                return await HealthCheckAsync(args);
            case "owner":
                return await RunWithHostAsync(
                    args,
                    configurationOverrides,
                    services => OwnerCommands.RunAsync(args, services, stdin ?? Console.In, stdout ?? Console.Out, stderr ?? Console.Error));
            default:
                return null;
        }
    }

    /// <summary>
    /// Container health probe (the runtime image has no shell or curl): exits 0 only if /health/ready answers 200.
    /// Restricted to loopback so it cannot be used to reach other hosts.
    /// </summary>
    private static async Task<int> HealthCheckAsync(string[] args)
    {
        var url = args.Length > 1 ? args[1] : "http://127.0.0.1:8080/health/ready";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsLoopback)
        {
            await Console.Error.WriteLineAsync("healthcheck only probes loopback addresses.");
            return 2;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        try
        {
            using var response = await http.GetAsync(uri);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException)
        {
            return 1;
        }
        catch (TaskCanceledException)
        {
            return 1;
        }
    }

    /// <summary>
    /// The web host reads ASPNETCORE_ENVIRONMENT but the generic host used by CLI verbs reads only
    /// DOTNET_ENVIRONMENT, so without this a verb could run as Production while the app runs as Development
    /// (or the reverse). Both entry points must agree. Explicit overrides win; the default is Production.
    /// </summary>
    public static string ResolveEnvironmentName(Func<string, string?> lookup) =>
        FirstNonBlank(lookup("ASPNETCORE_ENVIRONMENT"), lookup("DOTNET_ENVIRONMENT")) ?? Environments.Production;

    private static string? FirstNonBlank(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static async Task<int> RunWithHostAsync(string[] args, IReadOnlyDictionary<string, string?>? configurationOverrides, Func<IServiceProvider, Task<int>> command)
    {
        RuntimeSelfCheck.EnsureOrThrow();
        var environmentName = ResolveEnvironmentName(key =>
            configurationOverrides is not null && configurationOverrides.TryGetValue(key, out var overridden)
                ? overridden
                : Environment.GetEnvironmentVariable(key));
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { Args = args, EnvironmentName = environmentName });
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
