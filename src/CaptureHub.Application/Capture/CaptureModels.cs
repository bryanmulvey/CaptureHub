using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Api;
using CaptureHub.Domain.Notes;

namespace CaptureHub.Application.Capture;

public static class CaptureIntents
{
    public const string Auto = "auto";
    public const string Note = "note";
    public const string Checklist = "checklist";
    public const string Reminder = "reminder";

    public static readonly IReadOnlyList<string> All = [Auto, Note, Checklist, Reminder];
}

public static class CaptureOutcomes
{
    public const string Note = "note";
    public const string Checklist = "checklist";
    public const string ChecklistItem = "checklist_item";
    public const string Reminder = "reminder";
}

/// <summary>Contract limits for one capture (<c>CaptureInput</c>).</summary>
public static class CaptureLimits
{
    public const int TextMaxLength = NoteLimits.BodyMaxLength;
    public const int TitleMaxLength = NoteLimits.TitleMaxLength;
    public const int UrlMaxLength = 4096;

    /// <summary>The most tags one note can get from one capture, counting explicit ones and hashtags together.</summary>
    public const int MaxTagsPerCapture = 100;
}

/// <summary>
/// One capture request, already read from JSON. <see cref="Source"/> comes from how the caller authenticated, never from the
/// body. <see cref="HasReminder"/> stands in for the structured reminder until reminders exist (T12). <see cref="CanReadTags"/>
/// and <see cref="CanCreateTags"/> are what the caller is allowed to do beyond writing notes (spec 08: choosing tags needs
/// <c>tags:read</c>, creating one from a hashtag needs <c>tags:write</c>); a browser session has both.
/// </summary>
public sealed record CaptureCommand(
    Guid ClientMutationId,
    string Source,
    string? Text,
    string? Title,
    string? Url,
    IReadOnlyList<Guid>? TagIds,
    string Intent,
    IReadOnlyList<string>? Items,
    bool HasReminder,
    bool CanReadTags,
    bool CanCreateTags);

public sealed record CaptureWarningDto(string Code, string Message);

/// <summary>The contract's <c>CaptureResult</c>: minimal IDs and the original outcome, never note text.</summary>
public sealed record CaptureResultDto(
    Guid NoteId,
    Guid? ItemId,
    Guid? ReminderId,
    long Version,
    string Outcome,
    IReadOnlyList<Guid> AppliedRuleIds,
    IReadOnlyList<CaptureWarningDto> Warnings);

public enum CaptureResponseKind
{
    /// <summary>The capture was committed now.</summary>
    Created,

    /// <summary>The same request was committed before; its original result is returned.</summary>
    Replayed,

    /// <summary>A stored result was read.</summary>
    Ok,
    NotFound,
    ValidationFailed,

    /// <summary>403: the capture chooses tags and the caller may not read tags.</summary>
    InsufficientScope,

    /// <summary>409: the client mutation ID was committed with different content.</summary>
    MutationIdReused,

    /// <summary>409: concurrent changes kept the capture from committing after several attempts; sending it again is safe.</summary>
    Contended,
}

public sealed record CaptureResponse(CaptureResponseKind Kind)
{
    public CaptureResultDto? Result { get; init; }

    /// <summary>For <see cref="CaptureResponseKind.Ok"/> and <see cref="CaptureResponseKind.Replayed"/>: the note's version now, if the note still exists.</summary>
    public long? NoteVersion { get; init; }

    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }
}

/// <summary>The capture use cases. Every method works for the owner in <c>IOwnerContext</c>.</summary>
public interface ICaptureService
{
    Task<CaptureResponse> CaptureAsync(CaptureCommand command, CancellationToken cancellationToken);

    Task<CaptureResponse> GetResultAsync(Guid clientMutationId, CancellationToken cancellationToken);
}

/// <summary>
/// The durable-dedup fingerprint of a capture: SHA-256 of a canonical JSON form of what the request <em>means</em>. Defaults
/// are written out (so an absent <c>intent</c> equals <c>"auto"</c>), explicit tags are a sorted set, and the source and
/// <c>clientCapturedAt</c> are left out (the first is the transport, the second is display metadata), so a retry through
/// another route or with a later timestamp is still the same capture. The text is hashed as sent, not trimmed: a different
/// amount of whitespace is a different submission.
/// </summary>
public static class CaptureFingerprint
{
    public static string Compute(CaptureCommand command, IEnumerable<FileFingerprint>? files = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("files");
            foreach (var file in files ?? [])
            {
                writer.WriteStartObject();
                writer.WriteString("name", file.FileName);
                writer.WriteNumber("size", file.Size);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteString("intent", command.Intent);
            writer.WriteStartArray("items");
            foreach (var item in command.Items ?? [])
            {
                writer.WriteStringValue(item);
            }

            writer.WriteEndArray();
            writer.WriteBoolean("reminder", command.HasReminder);
            writer.WriteStartArray("tagIds");
            foreach (var id in (command.TagIds ?? []).Distinct().Select(id => id.ToString("D")).Order(StringComparer.Ordinal))
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();
            writer.WriteString("text", command.Text ?? string.Empty);
            writer.WriteString("title", command.Title);
            writer.WriteString("url", command.Url);
            writer.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));
    }
}
