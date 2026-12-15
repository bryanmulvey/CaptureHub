using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CaptureHub.Application.Api;

public enum IdempotencyOutcome
{
    /// <summary>No record for this key: run the operation and stage its response.</summary>
    Miss,

    /// <summary>Same key and same request: return the stored response without running the operation.</summary>
    Replay,

    /// <summary>Same key but a different request: 409 <c>idempotency_key_reused</c>.</summary>
    Conflict,
}

public sealed record StoredResponse(int Status, string Body);

public sealed record IdempotencyLookup(IdempotencyOutcome Outcome, StoredResponse? Response = null);

/// <summary>
/// How a request wants to be remembered for replay. A use case looks the key up, stages its response and commits both with the
/// change. <see cref="Serialize"/> turns the result into the exact bytes that will be stored, so a replay is byte-identical.
/// </summary>
public sealed record IdempotencyRequest(string Method, string Route, string Key, string Fingerprint, Func<object, string> Serialize);

/// <summary>
/// Remembers successful responses for an <c>Idempotency-Key</c> for seven days, scoped to owner, method and the concrete
/// route (which includes target IDs). The lookup runs after authentication and scope checks but before the If-Match check,
/// so a retried request replays even though its version is now stale (spec 06). Staging adds the record to the same unit
/// of work as the mutation, so the response is stored if and only if the change is.
/// </summary>
public interface IIdempotencyStore
{
    Task<IdempotencyLookup> FindAsync(string method, string route, string key, string fingerprint, CancellationToken cancellationToken);

    /// <summary>Adds the record to the current unit of work; the caller's <c>SaveChanges</c> commits it with the mutation.</summary>
    void Stage(string method, string route, string key, string fingerprint, StoredResponse response);
}

public static class IdempotencyRules
{
    public const int MaxKeyLength = 128;

    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <summary>Contract: 1 to 128 characters. Control characters are refused so a key can be logged and stored safely.</summary>
    public static bool IsValidKey(string? key) =>
        key is { Length: >= 1 and <= MaxKeyLength } && key.All(c => !char.IsControl(c));
}

/// <summary>
/// The request fingerprint: SHA-256 of the canonical request, lowercase hex. Canonical JSON sorts property names and drops
/// insignificant whitespace, so two encodings of the same request match; file content is represented by its hash, size and
/// position so a different file under the same key is a different request.
/// </summary>
public static class IdempotencyFingerprint
{
    public static string Compute(string method, string route, string? jsonBody, IEnumerable<FileFingerprint>? files = null)
    {
        var canonical = new StringBuilder()
            .Append(method.ToUpperInvariant()).Append('\n')
            .Append(route).Append('\n')
            .Append(jsonBody is null ? string.Empty : CanonicalJson(jsonBody)).Append('\n');
        foreach (var file in files ?? [])
        {
            canonical.Append(file.FileName).Append('|').Append(file.Size).Append('|').Append(file.Sha256).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    public static string CanonicalJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(document.RootElement, writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(item, writer);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}

/// <summary>A file part of a request as the fingerprint sees it. The content itself is never stored.</summary>
public sealed record FileFingerprint(string FileName, long Size, string Sha256);
