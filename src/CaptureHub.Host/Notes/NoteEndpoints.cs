using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Application.Notes;
using CaptureHub.Domain.Notes;
using CaptureHub.Host.Api;
using CaptureHub.Host.Auth;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Text;

namespace CaptureHub.Host.Notes;

/// <summary>Body of <c>createNote</c> (contract <c>NoteCreate</c>). Unknown fields and wrong types are rejected while it is read.</summary>
public sealed record CreateNoteRequest
{
    public required string Body { get; init; }

    public string? Title { get; init; }

    public string? Type { get; init; }

    public Guid[]? TagIds { get; init; }

    public string[]? Items { get; init; }

    public bool Pinned { get; init; }
}

/// <summary>The note operations (contract tag <c>notes</c>), mounted by operation ID. All behavior lives in <see cref="INoteService"/>.</summary>
public sealed class NoteEndpointModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapOperation("createNote", NoteEndpoints.Create);
        endpoints.MapOperation("getNote", NoteEndpoints.Get);
        endpoints.MapOperation("updateNote", NoteEndpoints.Update);
        endpoints.MapOperation("listNotes", NoteEndpoints.List);
        endpoints.MapOperation("archiveNote", NoteEndpoints.Archive);
        endpoints.MapOperation("trashNote", NoteEndpoints.Trash);
        endpoints.MapOperation("restoreNote", NoteEndpoints.Restore);
        endpoints.MapOperation("purgeNote", NoteEndpoints.Purge);
    }
}

internal static class NoteEndpoints
{
    internal static async Task<IResult> Create(HttpContext http, INoteService notes, IOptions<JsonOptions> json)
    {
        var raw = await RequestBody.ReadJsonAsync(http);
        var options = json.Value.SerializerOptions;
        CreateNoteRequest request;
        try
        {
            request = JsonSerializer.Deserialize<CreateNoteRequest>(raw, options) ?? throw new BadHttpRequestException("The body must be a JSON object.");
        }
        catch (JsonException)
        {
            throw new BadHttpRequestException("The body is not valid for this operation.");
        }

        var idempotency = RequestSupport.IdempotencyFor(http, raw, options);
        var command = new CreateNoteCommand(
            SourceOf(http),
            request.Body,
            request.Title,
            request.Type,
            request.TagIds,
            request.Items,
            request.Pinned);
        return ToResult(http, await notes.CreateAsync(command, idempotency, http.RequestAborted), options);
    }

    internal static async Task<IResult> Get(Guid noteId, HttpContext http, INoteService notes, IOptions<JsonOptions> json) =>
        ToResult(http, await notes.GetAsync(noteId, http.RequestAborted), json.Value.SerializerOptions);

    internal static async Task<IResult> Update(Guid noteId, HttpContext http, INoteService notes, IOptions<JsonOptions> json)
    {
        var raw = await RequestBody.ReadJsonAsync(http);
        var options = json.Value.SerializerOptions;
        var command = NotePatchParser.Parse(raw);
        if (command.IsEmpty)
        {
            return Problems.Create(http, ProblemCodes.ValidationFailed, errors: new Dictionary<string, string[]> { ["request"] = ["Send at least one field to change."] });
        }

        var idempotency = RequestSupport.IdempotencyFor(http, raw, options);
        return ToResult(http, await notes.UpdateAsync(noteId, command, RequestSupport.IfMatch(http), idempotency, http.RequestAborted), options);
    }

    internal static async Task<IResult> Archive(Guid noteId, HttpContext http, INoteService notes, IOptions<JsonOptions> json)
    {
        var options = json.Value.SerializerOptions;
        return ToResult(http, await notes.ArchiveAsync(noteId, RequestSupport.IfMatch(http), RequestSupport.IdempotencyFor(http, null, options), http.RequestAborted), options);
    }

    internal static async Task<IResult> Trash(Guid noteId, HttpContext http, INoteService notes, IOptions<JsonOptions> json)
    {
        var options = json.Value.SerializerOptions;
        return ToResult(http, await notes.TrashAsync(noteId, RequestSupport.IfMatch(http), RequestSupport.IdempotencyFor(http, null, options), http.RequestAborted), options);
    }

    internal static async Task<IResult> Restore(Guid noteId, HttpContext http, INoteService notes, IOptions<JsonOptions> json)
    {
        var options = json.Value.SerializerOptions;
        return ToResult(http, await notes.RestoreAsync(noteId, RequestSupport.IfMatch(http), RequestSupport.IdempotencyFor(http, null, options), http.RequestAborted), options);
    }

    internal static async Task<IResult> Purge(Guid noteId, HttpContext http, INoteService notes, IOptions<JsonOptions> json) =>
        ToResult(http, await notes.PurgeAsync(noteId, RequestSupport.IfMatch(http), http.RequestAborted), json.Value.SerializerOptions);

    internal static async Task<IResult> List(
        HttpContext http,
        INoteService notes,
        IOptions<JsonOptions> json,
        string? q,
        string? status,
        string? type,
        Guid[]? tagIds,
        string? tagMode,
        bool? includeDescendants,
        bool? pinned,
        bool? completed,
        string? createdFrom,
        string? createdTo,
        string? sort,
        int? limit,
        string? cursor)
    {
        // Search arrives with T09. Until then it is refused, not silently ignored, so a client never believes it filtered when it did not.
        if (!string.IsNullOrWhiteSpace(q))
        {
            return Problems.Create(http, ProblemCodes.ValidationFailed, errors: new Dictionary<string, string[]> { ["q"] = ["Search is not available yet."] });
        }

        var query = new ListNotesQuery
        {
            Status = status,
            Type = type,
            Pinned = pinned,
            Completed = completed,
            TagIds = tagIds,
            TagMode = tagMode,
            IncludeDescendants = includeDescendants,
            CreatedFrom = ParseInstant(createdFrom),
            CreatedTo = ParseInstant(createdTo),
            Sort = sort,
            Limit = limit ?? NoteListLimits.DefaultLimit,
            Cursor = cursor,
        };

        var result = await notes.ListAsync(query, http.RequestAborted);
        return result.Kind switch
        {
            ListNotesResultKind.Ok => Results.Content(JsonSerializer.Serialize(result.Page, json.Value.SerializerOptions), "application/json; charset=utf-8"),
            ListNotesResultKind.ValidationFailed => Problems.Create(http, ProblemCodes.ValidationFailed, errors: result.Errors),
            _ => Problems.Create(http, ProblemCodes.InvalidRequest, "The cursor is not valid for this request."),
        };
    }

    // ------------------------------------------------------------------ request helpers

    private static string SourceOf(HttpContext http) =>
        AuthConstants.CredentialOf(http.User) == CredentialKind.PersonalAccessToken ? NoteSource.Api : NoteSource.Web;

    private static Instant? ParseInstant(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var parsed = OffsetDateTimePattern.ExtendedIso.Parse(value);
        return parsed.Success ? parsed.Value.ToInstant() : throw new BadHttpRequestException("A date-time must be RFC 3339.");
    }

    // ------------------------------------------------------------------ response mapping

    private static IResult ToResult(HttpContext http, NoteResult result, JsonSerializerOptions options)
    {
        switch (result.Kind)
        {
            case NoteResultKind.Ok:
            case NoteResultKind.Created:
                var note = result.Note!;
                http.Response.Headers.ETag = Preconditions.FormatETag(note.Version);
                if (result.Kind == NoteResultKind.Created)
                {
                    http.Response.Headers.Location = $"{OperationCatalog.BasePath}/notes/{note.Id}";
                }

                return Results.Content(JsonSerializer.Serialize(note, options), "application/json; charset=utf-8", statusCode: result.Kind == NoteResultKind.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK);

            case NoteResultKind.Replayed:
                // The original response, byte for byte, with the headers that went with it.
                AddReplayHeaders(http, result.Replay!);
                return Results.Content(result.Replay!.Body, "application/json; charset=utf-8", statusCode: result.Replay.Status);

            case NoteResultKind.NoContent:
                return Results.NoContent();
            case NoteResultKind.NotFound:
                return Problems.Create(http, ProblemCodes.NotFound);
            case NoteResultKind.ValidationFailed:
                return Problems.Create(http, ProblemCodes.ValidationFailed, errors: result.Errors);
            case NoteResultKind.PreconditionRequired:
                return Problems.Create(http, ProblemCodes.PreconditionRequired);
            case NoteResultKind.PreconditionMalformed:
                return Problems.Create(http, ProblemCodes.InvalidRequest, "If-Match must be the quoted version from the ETag header.");
            case NoteResultKind.PreconditionFailed:
                if (result.CurrentVersion is { } current)
                {
                    http.Response.Headers.ETag = Preconditions.FormatETag(current); // the version to reload
                }

                return Problems.Create(http, ProblemCodes.PreconditionFailed);
            case NoteResultKind.WrongState:
                return Problems.Create(http, ProblemCodes.Conflict, result.Detail);
            case NoteResultKind.IdempotencyKeyReused:
                return Problems.Create(http, ProblemCodes.IdempotencyKeyReused);
            default:
                throw new InvalidOperationException("Unhandled note result.");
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
                http.Response.Headers.Location = $"{OperationCatalog.BasePath}/notes/{id.GetString()}";
            }
        }
        catch (JsonException)
        {
            // A stored body is always our own JSON; if it ever is not, the response is still sent without the extra headers.
        }
    }
}

/// <summary>Reads the <c>updateNote</c> body (contract <c>NotePatch</c>).</summary>
public static class NotePatchParser
{
    /// <summary>
    /// Reads a PATCH body by hand because "field absent" and "field is null" mean different things (only the title can be cleared).
    /// Unknown fields, duplicate fields and wrong types are 400, like the strict typed bodies.
    /// </summary>
    public static UpdateNoteCommand Parse(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new BadHttpRequestException("The body must be a JSON object.");
            }

            var command = new UpdateNoteCommand();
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
                    case "title":
                        command = command with { HasTitle = true, Title = value.ValueKind == JsonValueKind.Null ? null : ReadString(value) };
                        break;
                    case "body":
                        command = command with { Body = ReadString(value) };
                        break;
                    case "completed":
                        command = command with { Completed = ReadBool(value) };
                        break;
                    case "pinned":
                        command = command with { Pinned = ReadBool(value) };
                        break;
                    case "tagIds":
                        command = command with { TagIds = ReadTagIds(value) };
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

    private static bool ReadBool(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new BadHttpRequestException("A field has the wrong type."),
    };

    private static Guid[] ReadTagIds(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new BadHttpRequestException("A field has the wrong type.");
        }

        return [.. value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var id) ? id : throw new BadHttpRequestException("A tag ID is not a UUID."))];
    }
}
