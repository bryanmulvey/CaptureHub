using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Application.Capture;
using CaptureHub.Domain.Notes;
using CaptureHub.Host.Api;
using CaptureHub.Host.Auth;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using NodaTime.Text;

namespace CaptureHub.Host.Capture;

/// <summary>
/// Body of <c>capture</c> (contract <c>CaptureInput</c>). Unknown fields and wrong types are rejected while it is read. The
/// reminder is read as raw JSON because reminders arrive with T12; until then its presence is refused, and its shape is not
/// interpreted.
/// </summary>
public sealed record CaptureRequest
{
    public required Guid ClientMutationId { get; init; }

    public string? Text { get; init; }

    public string? Title { get; init; }

    public string? Url { get; init; }

    public Guid[]? TagIds { get; init; }

    public string? Intent { get; init; }

    public string[]? Items { get; init; }

    public JsonElement? Reminder { get; init; }

    /// <summary>
    /// When the client captured the text, as an RFC 3339 date-time (an offset is allowed, unlike the UTC-only instants the API
    /// sends). It is validated and then not stored: the server's own clock decides <c>createdAt</c>.
    /// </summary>
    public string? ClientCapturedAt { get; init; }
}

/// <summary>The capture operations (contract tag <c>capture</c>), mounted by operation ID. All behavior lives in <see cref="ICaptureService"/>.</summary>
public sealed class CaptureEndpointModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapOperation("capture", CaptureEndpoints.Capture);
        endpoints.MapOperation("getCaptureResult", CaptureEndpoints.GetResult);
    }
}

internal static class CaptureEndpoints
{
    internal static async Task<IResult> Capture(HttpContext http, ICaptureService capture, IOptions<JsonOptions> json)
    {
        var raw = await RequestBody.ReadJsonAsync(http);
        var options = json.Value.SerializerOptions;
        CaptureRequest request;
        try
        {
            request = JsonSerializer.Deserialize<CaptureRequest>(raw, options) ?? throw new BadHttpRequestException("The body must be a JSON object.");
        }
        catch (JsonException)
        {
            throw new BadHttpRequestException("The body is not valid for this operation.");
        }

        if (request.ClientCapturedAt is not null && !OffsetDateTimePattern.ExtendedIso.Parse(request.ClientCapturedAt).Success)
        {
            throw new BadHttpRequestException("clientCapturedAt must be an RFC 3339 date-time.");
        }

        var command = new CaptureCommand(
            request.ClientMutationId,
            SourceOf(http),
            request.Text,
            request.Title,
            request.Url,
            request.TagIds,
            request.Intent ?? CaptureIntents.Auto,
            request.Items,
            request.Reminder is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) },
            Allows(http, Scopes.TagsRead),
            Allows(http, Scopes.TagsWrite));
        return ToResult(http, await capture.CaptureAsync(command, http.RequestAborted), options);
    }

    internal static async Task<IResult> GetResult(Guid mutationId, HttpContext http, ICaptureService capture, IOptions<JsonOptions> json) =>
        ToResult(http, await capture.GetResultAsync(mutationId, http.RequestAborted), json.Value.SerializerOptions);

    /// <summary>A browser session holds every owner scope; a personal access token holds only the ones it was given.</summary>
    private static bool Allows(HttpContext http, string scope) =>
        AuthConstants.CredentialOf(http.User) == CredentialKind.Cookie || AuthConstants.ScopesOf(http.User).Contains(scope);

    /// <summary>A personal access token means a script or tool (<c>api</c>); the browser session means the web app.</summary>
    private static string SourceOf(HttpContext http) =>
        AuthConstants.CredentialOf(http.User) == CredentialKind.PersonalAccessToken ? NoteSource.Api : NoteSource.Web;

    private static IResult ToResult(HttpContext http, CaptureResponse response, JsonSerializerOptions options)
    {
        switch (response.Kind)
        {
            case CaptureResponseKind.Created:
            case CaptureResponseKind.Replayed:
            case CaptureResponseKind.Ok:
                var result = response.Result!;
                if (response.Kind != CaptureResponseKind.Ok)
                {
                    // A replay answers exactly like the first response, so a client that lost it can carry on as if it arrived.
                    http.Response.Headers.Location = $"{OperationCatalog.BasePath}/notes/{result.NoteId}";
                }

                var version = response.Kind == CaptureResponseKind.Created ? result.Version : response.NoteVersion;
                if (version is { } current)
                {
                    http.Response.Headers.ETag = Preconditions.FormatETag(current); // omitted once the note has been purged
                }

                return Results.Content(
                    JsonSerializer.Serialize(result, options),
                    "application/json; charset=utf-8",
                    statusCode: response.Kind == CaptureResponseKind.Ok ? StatusCodes.Status200OK : StatusCodes.Status201Created);
            case CaptureResponseKind.InsufficientScope:
                return Problems.Create(http, ProblemCodes.InsufficientScope, "Choosing tags needs the tags:read scope.");
            case CaptureResponseKind.NotFound:
                return Problems.Create(http, ProblemCodes.NotFound);
            case CaptureResponseKind.ValidationFailed:
                return Problems.Create(http, ProblemCodes.ValidationFailed, errors: response.Errors);
            case CaptureResponseKind.MutationIdReused:
                return Problems.Create(http, ProblemCodes.MutationIdReused);
            case CaptureResponseKind.Contended:
                return Problems.Create(http, ProblemCodes.Conflict, "The capture could not be saved because of other changes at the same time. Send it again.");
            default:
                throw new InvalidOperationException("Unhandled capture result.");
        }
    }
}
