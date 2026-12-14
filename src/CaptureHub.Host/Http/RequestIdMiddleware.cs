using System.Text.RegularExpressions;
using CaptureHub.Application.Security;

namespace CaptureHub.Host.Http;

/// <summary>
/// Establishes the request ID used as the trace ID everywhere (responses, Problem Details, logs, outbox rows later).
/// A caller-supplied ID is accepted only if it is short and made of safe characters.
/// </summary>
public sealed partial class RequestIdMiddleware(RequestDelegate next, ILogger<RequestIdMiddleware> logger)
{
    public const string HeaderName = "X-Request-Id";

    [GeneratedRegex("^[A-Za-z0-9._-]{8,64}$")]
    private static partial Regex SafeId();

    public static string Resolve(string? incoming) =>
        incoming is not null && SafeId().IsMatch(incoming) ? incoming : Guid.NewGuid().ToString("N");

    public async Task InvokeAsync(HttpContext context, CorrelationContext correlation)
    {
        var id = Resolve(context.Request.Headers[HeaderName].FirstOrDefault());
        context.TraceIdentifier = id;
        correlation.Id = id;
        context.Response.Headers[HeaderName] = id;
        using (logger.BeginScope(new Dictionary<string, object> { ["requestId"] = id }))
        {
            await next(context);
        }
    }
}
