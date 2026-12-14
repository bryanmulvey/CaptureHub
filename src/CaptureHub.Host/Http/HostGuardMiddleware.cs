using System.Net;
using CaptureHub.Host.Configuration;

namespace CaptureHub.Host.Http;

/// <summary>
/// Rejects requests whose Host header is not the configured public host (spec 08). Container health checks
/// may call /health/* on loopback with any Host. Outside Production, localhost names are also accepted.
/// </summary>
public sealed class HostGuardMiddleware(RequestDelegate next, AppSettings settings)
{
    private static readonly string[] LocalNames = ["localhost", "127.0.0.1", "[::1]", "::1"];

    public async Task InvokeAsync(HttpContext context)
    {
        var host = context.Request.Host.Host;
        var allowed = string.Equals(host, settings.PublicOrigin.Host, StringComparison.OrdinalIgnoreCase)
            || (!settings.IsProduction && LocalNames.Contains(host, StringComparer.OrdinalIgnoreCase))
            || IsLoopbackHealthProbe(context);

        if (!allowed)
        {
            await Problems.Create(context, StatusCodes.Status400BadRequest, "invalid_host", "Invalid host").ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    private static bool IsLoopbackHealthProbe(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/health")
        && context.Connection.RemoteIpAddress is { } ip
        && IPAddress.IsLoopback(ip);
}
