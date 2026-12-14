using System.Text.Json.Serialization;
using CaptureHub.Application.Api;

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
    /// <summary>
    /// Stable code and fixed title for a response that carries only a status (for example Kestrel's own 413 or a routing 405),
    /// so every error body is Problem Details (contract: error responses are application/problem+json).
    /// </summary>
    public static ProblemCode ForStatus(int status) => ProblemCodes.ForStatus(status);

    /// <summary>
    /// Titles and details are fixed text, never echoed input; field errors name fields and rules only.
    /// The status is the code's own, so a code can never travel with two different statuses.
    /// </summary>
    public static IResult Create(
        HttpContext context,
        ProblemCode problem,
        string? detail = null,
        IReadOnlyDictionary<string, string[]>? errors = null) =>
        Results.Json(
            new ProblemBody(problem.TypeUri, problem.Title, problem.Status, problem.Code, context.TraceIdentifier, detail, errors),
            statusCode: problem.Status,
            contentType: "application/problem+json");

    /// <summary>For statuses chosen at run time (status-only framework responses): the body's status is the response's.</summary>
    public static IResult Create(HttpContext context, int status) => Create(context, ForStatus(status) with { Status = status });
}
