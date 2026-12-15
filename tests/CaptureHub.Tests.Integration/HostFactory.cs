using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CaptureHub.Tests.Integration;

/// <summary>Boots the real Host against a real database and a throwaway data volume.</summary>
public sealed class HostFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _publicOrigin;
    private readonly Action<IServiceCollection>? _configureServices;

    public HostFactory(
        string connectionString,
        string? dataRoot = null,
        string publicOrigin = "http://localhost",
        Action<IServiceCollection>? configureServices = null)
    {
        _connectionString = connectionString;
        _publicOrigin = publicOrigin;
        _configureServices = configureServices;
        DataRoot = dataRoot ?? Path.Combine(Path.GetTempPath(), $"ch-test-{Guid.NewGuid():N}");
    }

    public string DataRoot { get; }

    public CapturingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("PUBLIC_ORIGIN", _publicOrigin);
        builder.UseSetting("DB_CONNECTION", _connectionString);
        builder.UseSetting("DATA_ROOT", DataRoot);
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(Logs);
            // The background job server stays off unless a test is about background work, so hosts start and stop quickly.
            services.Configure<CaptureHub.Infrastructure.Jobs.BackgroundJobsOptions>(options => options.Enabled = false);
            _configureServices?.Invoke(services);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(DataRoot))
        {
            Directory.Delete(DataRoot, recursive: true);
        }
    }
}

/// <summary>Records every log line so tests can assert that personal data never reaches logs (spec 08/10).</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines];

    public ILogger CreateLogger(string categoryName) => new Capturing(categoryName, _lines);

    public void Dispose()
    {
    }

    private sealed class Capturing(string category, System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue($"{logLevel} {category} {formatter(state, exception)} {exception?.GetType().Name}");
    }
}
