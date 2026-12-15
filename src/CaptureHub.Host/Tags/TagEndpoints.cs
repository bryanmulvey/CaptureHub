using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Application.Tags;
using CaptureHub.Host.Api;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace CaptureHub.Host.Tags;

/// <summary>Body of <c>createTag</c> (contract <c>TagCreate</c>). Unknown fields and wrong types are rejected while it is read.</summary>
public sealed record CreateTagRequest
{
    public required string Name { get; init; }

    public Guid? ParentId { get; init; }

    public string? Color { get; init; }

    public int? SortOrder { get; init; }
}

/// <summary>The tag operations (contract tag <c>tags</c>), mounted by operation ID. All behavior lives in <see cref="ITagService"/>.</summary>
public sealed class TagEndpointModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapOperation("listTags", TagEndpoints.List);
        endpoints.MapOperation("createTag", TagEndpoints.Create);
        endpoints.MapOperation("updateTag", TagEndpoints.Update);
        endpoints.MapOperation("deleteTag", TagEndpoints.Delete);
    }
}

internal static class TagEndpoints
{
    internal static async Task<IResult> List(HttpContext http, ITagService tags, IOptions<JsonOptions> json, int? limit, string? cursor) =>
        ToResult(http, await tags.ListAsync(limit ?? TagListLimits.DefaultLimit, cursor, http.RequestAborted), json.Value.SerializerOptions);

    internal static async Task<IResult> Create(HttpContext http, ITagService tags, IOptions<JsonOptions> json)
    {
        var raw = await RequestBody.ReadJsonAsync(http);
        var options = json.Value.SerializerOptions;
        CreateTagRequest request;
        try
        {
            request = JsonSerializer.Deserialize<CreateTagRequest>(raw, options) ?? throw new BadHttpRequestException("The body must be a JSON object.");
        }
        catch (JsonException)
        {
            throw new BadHttpRequestException("The body is not valid for this operation.");
        }

        var idempotency = RequestSupport.IdempotencyFor(http, raw, options);
        return ToResult(http, await tags.CreateAsync(new CreateTagCommand(request.Name, request.ParentId, request.Color, request.SortOrder), idempotency, http.RequestAborted), options);
    }

    internal static async Task<IResult> Update(Guid tagId, HttpContext http, ITagService tags, IOptions<JsonOptions> json)
    {
        var command = TagPatchParser.Parse(await RequestBody.ReadJsonAsync(http));
        if (command.IsEmpty)
        {
            return Problems.Create(http, ProblemCodes.ValidationFailed, errors: new Dictionary<string, string[]> { ["request"] = ["Send at least one field to change."] });
        }

        return ToResult(http, await tags.UpdateAsync(tagId, command, RequestSupport.IfMatch(http), http.RequestAborted), json.Value.SerializerOptions);
    }

    internal static async Task<IResult> Delete(Guid tagId, HttpContext http, ITagService tags, IOptions<JsonOptions> json) =>
        ToResult(http, await tags.DeleteAsync(tagId, RequestSupport.IfMatch(http), http.RequestAborted), json.Value.SerializerOptions);

    private static IResult ToResult(HttpContext http, TagResult result, JsonSerializerOptions options)
    {
        switch (result.Kind)
        {
            case TagResultKind.Ok:
            case TagResultKind.Created:
                if (result.Page is { } page)
                {
                    return Results.Content(JsonSerializer.Serialize(page, options), "application/json; charset=utf-8");
                }

                var tag = result.Tag!;
                http.Response.Headers.ETag = Preconditions.FormatETag(tag.Version);
                if (result.Kind == TagResultKind.Created)
                {
                    http.Response.Headers.Location = $"{OperationCatalog.BasePath}/tags/{tag.Id}";
                }

                return Results.Content(JsonSerializer.Serialize(tag, options), "application/json; charset=utf-8", statusCode: result.Kind == TagResultKind.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK);

            case TagResultKind.Replayed:
                AddReplayHeaders(http, result.Replay!);
                return Results.Content(result.Replay!.Body, "application/json; charset=utf-8", statusCode: result.Replay.Status);

            case TagResultKind.NoContent:
                return Results.NoContent();
            case TagResultKind.NotFound:
                return Problems.Create(http, ProblemCodes.NotFound);
            case TagResultKind.ValidationFailed:
                return Problems.Create(http, ProblemCodes.ValidationFailed, errors: result.Errors);
            case TagResultKind.Conflict:
                return Problems.Create(http, ProblemCodes.Conflict, result.Detail);
            case TagResultKind.PreconditionRequired:
                return Problems.Create(http, ProblemCodes.PreconditionRequired);
            case TagResultKind.PreconditionMalformed:
                return Problems.Create(http, ProblemCodes.InvalidRequest, "If-Match must be the quoted version from the ETag header.");
            case TagResultKind.PreconditionFailed:
                if (result.CurrentVersion is { } current)
                {
                    http.Response.Headers.ETag = Preconditions.FormatETag(current);
                }

                return Problems.Create(http, ProblemCodes.PreconditionFailed);
            case TagResultKind.IdempotencyKeyReused:
                return Problems.Create(http, ProblemCodes.IdempotencyKeyReused);
            case TagResultKind.InvalidCursor:
                return Problems.Create(http, ProblemCodes.InvalidRequest, "The cursor is not valid for this request.");
            default:
                throw new InvalidOperationException("Unhandled tag result.");
        }
    }

    private static void AddReplayHeaders(HttpContext http, StoredResponse stored)
    {
        try
        {
            using var document = JsonDocument.Parse(stored.Body);
            if (document.RootElement.TryGetProperty("version", out var version) && version.TryGetInt64(out var v))
            {
                http.Response.Headers.ETag = Preconditions.FormatETag(v);
            }

            if (stored.Status == StatusCodes.Status201Created
                && document.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            {
                http.Response.Headers.Location = $"{OperationCatalog.BasePath}/tags/{id.GetString()}";
            }
        }
        catch (JsonException)
        {
            // A stored body is always our own JSON; if it ever is not, the response is still sent without the extra headers.
        }
    }
}

/// <summary>Reads the <c>updateTag</c> body (contract <c>TagPatch</c>) by hand because an absent <c>parentId</c> and a null one differ: null moves the tag to the top level.</summary>
public static class TagPatchParser
{
    public static UpdateTagCommand Parse(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new BadHttpRequestException("The body must be a JSON object.");
            }

            var command = new UpdateTagCommand();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw new BadHttpRequestException("A field appears twice.");
                }

                var value = property.Value;
                switch (property.Name)
                {
                    case "name":
                        command = command with { Name = ReadString(value) };
                        break;
                    case "color":
                        command = command with { Color = ReadString(value) };
                        break;
                    case "parentId":
                        command = command with { HasParent = true, ParentId = value.ValueKind == JsonValueKind.Null ? null : ReadGuid(value) };
                        break;
                    case "sortOrder":
                        command = command with { SortOrder = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var order) ? order : throw new BadHttpRequestException("A field has the wrong type.") };
                        break;
                    default:
                        throw new BadHttpRequestException("An unknown field was sent.");
                }
            }

            return command;
        }
        catch (JsonException)
        {
            throw new BadHttpRequestException("The body is not valid JSON.");
        }
    }

    private static string ReadString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new BadHttpRequestException("A field has the wrong type.");

    private static Guid ReadGuid(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : throw new BadHttpRequestException("A field is not a UUID.");
}
