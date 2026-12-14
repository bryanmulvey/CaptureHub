namespace CaptureHub.Spike.OAuthMcp;

/// <summary>Manual entry point; named explicitly so it does not clash with the Host's public Program type.</summary>
public static class SpikeEntryPoint
{
    public static async Task Main()
    {
        var connection = Environment.GetEnvironmentVariable("SPIKE_DB_CONNECTION")
            ?? throw new InvalidOperationException("SPIKE_DB_CONNECTION is required");
        await using var running = await SpikeServer.StartAsync(connection);
        Console.WriteLine($"Spike MCP resource server listening at {running.McpUri}");
        await running.App.WaitForShutdownAsync();
    }
}
