using System.Text.Json.Serialization;

namespace CaptureHub.Host.Http;

/// <summary>RFC 9457 Problem Details body with the stable machine code and trace ID required by the contract.</summary>
public sealed record ProblemBody(
    string Type,
    string Title,
    int Status,
    string Code,
    string TraceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string[]>? Errors = null);

public static class Problems
{
    public const string TypeBase = "https://capturehub.local/problems/";

    /// <summary>
    /// Stable code and fixed title for a response that carries only a status (for example Kestrel's own 413 or a routing 405),
    /// so every error body is Problem Details (contract: error responses are application/problem+json).
    /// </summary>
    public static (string Code, string Title) ForStatus(int status) => status switch
    {
        StatusCodes.Status400BadRequest => ("invalid_request", "Malformed request"),
        StatusCodes.Status401Unauthorized => ("unauthenticated", "Authentication required"),
        StatusCodes.Status403Forbidden => ("forbidden", "Access denied"),
        StatusCodes.Status404NotFound => ("not_found", "Not found"),
        StatusCodes.Status405MethodNotAllowed => ("method_not_allowed", "Method not allowed"),
        StatusCodes.Status408RequestTimeout => ("request_timeout", "Request timed out"),
        StatusCodes.Status413PayloadTooLarge => ("payload_too_large", "Request body too large"),
        StatusCodes.Status415UnsupportedMediaType => ("unsupported_media_type", "Unsupported media type"),
        StatusCodes.Status429TooManyRequests => ("too_many_attempts", "Too many requests"),
        >= 500 => ("internal_error", "Unexpected error"),
        _ => ("request_failed", "Request failed"),
    };

    /// <summary>Titles and details are fixed text, never echoed input; field errors name fields and rules only.</summary>
    public static IResult Create(
        HttpContext context,
        int status,
        string code,
        string title,
        string? detail = null,
        IReadOnlyDictionary<string, string[]>? errors = null) =>
        Results.Json(
            new ProblemBody(TypeBase + code.Replace('_', '-'), title, status, code, context.TraceIdentifier, detail, errors),
            statusCode: status,
            contentType: "application/problem+json");
}
