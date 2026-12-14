using System.Diagnostics;

namespace CaptureHub.Host.Http;

/// <summary>
/// One structured line per request: method, route template, status, duration. Deliberately omits the query
/// string and any body (search text and notes are personal data; spec 03/08). Replaces the framework's
/// request logging, which is turned down to Warning.
/// </summary>
public sealed class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
            logger.LogInformation(
                "HTTP {Method} {Route} -> {Status} in {ElapsedMs:0.0} ms",
                context.Request.Method,
                route,
                context.Response.StatusCode,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
