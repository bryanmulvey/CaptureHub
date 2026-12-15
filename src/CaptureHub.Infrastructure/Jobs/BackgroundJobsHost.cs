using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CaptureHub.Infrastructure.Jobs;

public sealed class BackgroundJobsOptions
{
    /// <summary>Tests that do not exercise background work switch the server off so a host starts and stops quickly.</summary>
    public bool Enabled { get; set; } = true;

    public int WorkerCount { get; set; } = 2;

    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(15);
}

internal sealed record JobStorageSettings(string ConnectionString);

/// <summary>
/// Runs Hangfire inside the host process (ADR-007): PostgreSQL-backed storage in its own <c>hangfire</c> schema, a server with a
/// small bounded worker pool, and the recurring housekeeping job. There is no dashboard and no public endpoint. Storage, server
/// and job manager are instances owned by this host rather than process-wide singletons, so several hosts (tests) can coexist.
/// Each job runs in a fresh DI scope.
/// </summary>
internal sealed class BackgroundJobsHost(
    IOptions<BackgroundJobsOptions> options,
    JobStorageSettings settings,
    IServiceScopeFactory scopes,
    ILogger<BackgroundJobsHost> logger) : IHostedService, IDisposable
{
    private BackgroundJobServer? _server;
    private PostgreSqlStorage? _storage;

    /// <summary>Null when jobs are disabled. Tests use it to run the recurring job now instead of waiting for the hour.</summary>
    public IRecurringJobManager? Recurring { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("background jobs are disabled");
            return Task.CompletedTask;
        }

        var storageOptions = new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = true };
        _storage = new PostgreSqlStorage(new Hangfire.PostgreSql.Factories.NpgsqlConnectionFactory(settings.ConnectionString, storageOptions, _ => { }), storageOptions);

        var manager = new RecurringJobManager(_storage);
        manager.AddOrUpdate<MaintenanceJobs>(MaintenanceJobs.JobId, job => job.RunAsync(CancellationToken.None), Cron.Hourly(17));
        Recurring = manager;

        _server = new BackgroundJobServer(
            new BackgroundJobServerOptions
            {
                WorkerCount = Math.Clamp(options.Value.WorkerCount, 1, 8),
                SchedulePollingInterval = options.Value.PollingInterval,
                Activator = new ScopedJobActivator(scopes),
            },
            _storage);

        // Catch up after a restart instead of waiting up to an hour for the next scheduled run.
        manager.Trigger(MaintenanceJobs.JobId);
        logger.LogInformation("background jobs started with {Workers} workers", options.Value.WorkerCount);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _server?.SendStop();
        return _server is null ? Task.CompletedTask : Task.Run(() => _server.WaitForShutdown(TimeSpan.FromSeconds(10)), cancellationToken);
    }

    public void Dispose()
    {
        _server?.Dispose();
    }
}

/// <summary>Resolves each job's class from a fresh DI scope, so a job gets its own database context and owner-less (system) scope.</summary>
internal sealed class ScopedJobActivator(IServiceScopeFactory scopes) : JobActivator
{
    public override object ActivateJob(Type jobType) =>
        throw new InvalidOperationException("Jobs are activated within a scope.");

    public override JobActivatorScope BeginScope(JobActivatorContext context) => new Scope(scopes.CreateScope());

    private sealed class Scope(IServiceScope scope) : JobActivatorScope
    {
        public override object Resolve(Type type) => ActivatorUtilities.GetServiceOrCreateInstance(scope.ServiceProvider, type);

        public override void DisposeScope() => scope.Dispose();
    }
}
