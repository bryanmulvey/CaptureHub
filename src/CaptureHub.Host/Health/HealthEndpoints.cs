using CaptureHub.Application.Health;

namespace CaptureHub.Host.Health;

public static class HealthEndpoints
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        // Liveness: process only. No dependencies, no data.
        app.MapGet("/health/live", () => Results.Json(new { status = "live" })).ExcludeFromDescription().AllowAnonymous();

        // Readiness: database reachable AND migration-compatible, storage writable. Reports only check names and ok/fail.
        app.MapGet("/health/ready", async (IEnumerable<IReadinessCheck> checks, CancellationToken requestAborted) =>
        {
            var results = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var check in checks)
            {
                results[check.Name] = await RunAsync(check, requestAborted) ? "ok" : "fail";
            }

            var ready = results.Values.All(v => v == "ok");
            return Results.Json(
                new { status = ready ? "ready" : "unavailable", checks = results },
                statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).ExcludeFromDescription().AllowAnonymous();

        return app;
    }

    private static async Task<bool> RunAsync(IReadinessCheck check, CancellationToken requestAborted)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            return await check.CheckAsync(timeout.Token);
        }
        catch (Exception)
        {
            // Never surface exception text: it can contain hostnames, ports or connection details.
            return false;
        }
    }
}
