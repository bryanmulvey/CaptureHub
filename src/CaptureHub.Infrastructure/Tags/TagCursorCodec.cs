using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CaptureHub.Infrastructure.Tags;

/// <summary>Where a tag page stopped: the owner it was issued to, the last tag returned and its position, used when that tag is gone by the next request.</summary>
internal sealed record TagCursor(int V, Guid Owner, Guid LastId, int LastIndex);

/// <summary>Opaque, tamper-evident tag cursors, built like the note cursors (Data Protection, bound to the owner).</summary>
internal sealed class TagCursorCodec(IDataProtectionProvider provider)
{
    private const int Version = 1;

    private readonly IDataProtector _protector = provider.CreateProtector("CaptureHub.Tags.Cursor.v1");

    public string Protect(TagCursor cursor) => _protector.Protect(JsonSerializer.Serialize(cursor));

    public bool TryUnprotect(string value, out TagCursor cursor)
    {
        cursor = null!;
        try
        {
            var decoded = JsonSerializer.Deserialize<TagCursor>(_protector.Unprotect(value));
            if (decoded is null || decoded.V != Version || decoded.LastIndex < 0)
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
}
