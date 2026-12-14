namespace CaptureHub.Host.Http;

/// <summary>RFC 9457 Problem Details body with the stable machine code and trace ID required by the contract.</summary>
public sealed record ProblemBody(string Type, string Title, int Status, string Code, string TraceId);

public static class Problems
{
    public const string TypeBase = "https://capturehub.local/problems/";

    public static IResult Create(HttpContext context, int status, string code, string title) =>
        Results.Json(
            new ProblemBody(TypeBase + code.Replace('_', '-'), title, status, code, context.TraceIdentifier),
            statusCode: status,
            contentType: "application/problem+json");
}
