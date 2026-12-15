using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Notes;
using Microsoft.AspNetCore.DataProtection;

namespace CaptureHub.Infrastructure.Notes;

/// <summary>
/// The decoded position of a list page: the sort keys of the last row returned plus the owner and a hash of the filters it was
/// issued for. A cursor is only valid for the owner and the filters that produced it.
/// </summary>
internal sealed record NoteCursor(int V, Guid Owner, string Filter, bool Pinned, long CreatedTicks, long Rank, Guid Id);

/// <summary>
/// Cursors are opaque and tamper-evident (spec 05): the payload is encrypted and authenticated by ASP.NET Core Data Protection
/// with keys from the private volume, so a client can neither read nor forge one, and cannot move a cursor to another owner or
/// to different filters. Any cursor that does not verify is rejected the same way, without saying why.
/// </summary>
internal sealed class NoteCursorCodec(IDataProtectionProvider provider)
{
    private const int Version = 1;

    private readonly IDataProtector _protector = provider.CreateProtector("CaptureHub.Notes.Cursor.v1");

    public string Protect(NoteCursor cursor) => _protector.Protect(JsonSerializer.Serialize(cursor));

    public bool TryUnprotect(string value, out NoteCursor cursor)
    {
        cursor = null!;
        try
        {
            var decoded = JsonSerializer.Deserialize<NoteCursor>(_protector.Unprotect(value));
            if (decoded is null || decoded.V != Version)
            {
                return false;
            }

            cursor = decoded;
            return true;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>A stable hash of everything that decides which rows a list contains and in what order.</summary>
    public static string FilterHash(ListNotesQuery query, string status, string sort)
    {
        var canonical = string.Join(
            '|',
            status,
            query.Type ?? "-",
            query.Pinned?.ToString() ?? "-",
            query.Completed?.ToString() ?? "-",
            query.CreatedFrom?.ToUnixTimeTicks().ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            query.CreatedTo?.ToUnixTimeTicks().ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            sort,
            TagPart(query));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string TagPart(ListNotesQuery query) =>
        query.TagIds is { Count: > 0 } ids
            ? string.Join(',', ids.Distinct().Order()) + ";" + (query.TagMode ?? TagFilterMode.All) + ";" + (query.IncludeDescendants == true ? "d" : "-")
            : "-";
}
