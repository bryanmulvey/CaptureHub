using System.Globalization;

namespace CaptureHub.Application.Api;

public enum PreconditionOutcome
{
    /// <summary>The caller's version matches the current one.</summary>
    Satisfied,

    /// <summary>No If-Match header on an operation that requires one (428).</summary>
    Missing,

    /// <summary>The header is not a single quoted version such as <c>"3"</c> (400).</summary>
    Malformed,

    /// <summary>The caller's version is not the current one (412).</summary>
    Stale,
}

/// <summary>
/// Optimistic concurrency through <c>ETag: "&lt;version&gt;"</c> and <c>If-Match: "&lt;version&gt;"</c> (spec 06). Versions are
/// bigint counters, so the tag is the decimal version in double quotes. Only one exact tag is accepted: no weak
/// validators, no lists, no <c>*</c>, because every operation that needs a precondition needs the version it was based on.
/// </summary>
public static class Preconditions
{
    public static string FormatETag(long version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>Parses a single quoted decimal version. Returns false for anything else.</summary>
    public static bool TryParseETag(string? header, out long version)
    {
        version = 0;
        if (header is not { Length: >= 3 } value || value[0] != '"' || value[^1] != '"')
        {
            return false;
        }

        var digits = value.AsSpan(1, value.Length - 2);
        foreach (var c in digits)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version >= 0;
    }

    /// <summary>
    /// Decides a write against the aggregate's current version. A missing header is reported before staleness so a
    /// client that forgot the header learns it without learning anything about the resource.
    /// </summary>
    public static PreconditionOutcome Check(string? ifMatch, long currentVersion)
    {
        if (ifMatch is null)
        {
            return PreconditionOutcome.Missing;
        }

        if (!TryParseETag(ifMatch, out var expected))
        {
            return PreconditionOutcome.Malformed;
        }

        return expected == currentVersion ? PreconditionOutcome.Satisfied : PreconditionOutcome.Stale;
    }
}
