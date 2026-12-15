using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using Microsoft.AspNetCore.Http;

namespace CaptureHub.Host.Http;

/// <summary>Reads a request body as a JSON text, bounded by the server's request-size limit.</summary>
internal static class RequestBody
{
    public static async Task<string> ReadJsonAsync(HttpContext http)
    {
        if (!http.Request.HasJsonContentType())
        {
            throw new BadHttpRequestException("The body must be application/json.", StatusCodes.Status415UnsupportedMediaType);
        }

        using var reader = new StreamReader(http.Request.Body, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        try
        {
            var text = await reader.ReadToEndAsync(http.RequestAborted);
            return string.IsNullOrWhiteSpace(text) ? throw new BadHttpRequestException("The body is empty.") : text;
        }
        catch (DecoderFallbackException)
        {
            throw new BadHttpRequestException("The body is not valid UTF-8.");
        }
    }
}

/// <summary>Header handling shared by the operations that take <c>If-Match</c> and <c>Idempotency-Key</c>.</summary>
internal static class RequestSupport
{
    /// <summary>The If-Match header, or null when absent. Several values come back comma-joined, which is not a single version and so is refused as malformed.</summary>
    public static string? IfMatch(HttpContext http) => http.Request.Headers.IfMatch.Count == 0 ? null : http.Request.Headers.IfMatch.ToString();

    /// <summary>
    /// The Idempotency-Key header, if sent. An invalid key is a malformed request, never silently ignored: a client that
    /// believes it is protected against double-submits must be told when it is not.
    /// </summary>
    public static IdempotencyRequest? IdempotencyFor(HttpContext http, string? rawJson, JsonSerializerOptions options)
    {
        var values = http.Request.Headers["Idempotency-Key"];
        if (values.Count == 0)
        {
            return null;
        }

        if (values.Count > 1 || !IdempotencyRules.IsValidKey(values[0]))
        {
            throw new BadHttpRequestException("The Idempotency-Key header is not valid.");
        }

        var method = http.Request.Method;
        var route = http.Request.Path.Value!;
        return new IdempotencyRequest(method, route, values[0]!, IdempotencyFingerprint.Compute(method, route, rawJson), value => JsonSerializer.Serialize(value, value.GetType(), options));
    }
}
