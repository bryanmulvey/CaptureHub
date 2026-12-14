using CaptureHub.Host;
using CaptureHub.Host.Cli;
using CaptureHub.Host.Configuration;

try
{
    var cliResult = await Cli.TryRunAsync(args);
    if (cliResult is { } exitCode)
    {
        return exitCode;
    }

    var app = AppFactory.Build(args);
    await app.RunAsync();
    return 0;
}
catch (AppConfigurationException ex)
{
    // Startup must fail safely with a diagnostic that names settings, never values (OPS-001-B).
    await Console.Error.WriteLineAsync("Capture Hub cannot start:");
    foreach (var problem in ex.Problems)
    {
        await Console.Error.WriteLineAsync(" - " + problem);
    }

    return 78;
}
catch (InvalidOperationException ex) when (ex.Message.StartsWith("DATA_ROOT", StringComparison.Ordinal))
{
    await Console.Error.WriteLineAsync("Capture Hub cannot start: " + ex.Message);
    return 78;
}

// Exposed for WebApplicationFactory in integration tests.
public partial class Program;
