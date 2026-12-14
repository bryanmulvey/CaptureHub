using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CaptureHub.Infrastructure.Push;

/// <summary>A VAPID application server key pair. Both values are base64url, the format browsers use for applicationServerKey.</summary>
public sealed record VapidKeyPair(string PublicKey, string PrivateKey);

/// <summary>VAPID (RFC 8292): the signed header that tells a push service which application server is sending.</summary>
public static class Vapid
{
    /// <summary>RFC 8292 forbids tokens that live longer than 24 hours.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(24);

    public static VapidKeyPair Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(true);
        var publicKey = new byte[] { 0x04 }.Concat(parameters.Q.X!).Concat(parameters.Q.Y!).ToArray();
        return new VapidKeyPair(Base64Url.Encode(publicKey), Base64Url.Encode(parameters.D!));
    }

    /// <summary>Builds <c>vapid t=&lt;jwt&gt;, k=&lt;public key&gt;</c> for one push service origin.</summary>
    public static string CreateAuthorizationHeader(Uri endpoint, string subject, DateTimeOffset now, TimeSpan lifetime, VapidKeyPair keys)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("https" or "http"))
        {
            throw new ArgumentException("The push endpoint must be an absolute http or https URL.", nameof(endpoint));
        }

        if (!(subject.StartsWith("mailto:", StringComparison.Ordinal) || subject.StartsWith("https://", StringComparison.Ordinal)))
        {
            throw new ArgumentException("The VAPID subject must be a mailto: or https: URI.", nameof(subject));
        }

        if (lifetime <= TimeSpan.Zero || lifetime > MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "A VAPID token lives at most 24 hours.");
        }

        var publicKey = Base64Url.Decode(keys.PublicKey);
        var privateKey = Base64Url.Decode(keys.PrivateKey);
        if (publicKey.Length != WebPushEncryption.PublicKeyLength || publicKey[0] != 0x04 || privateKey.Length != 32)
        {
            throw new ArgumentException("The VAPID key pair is malformed.", nameof(keys));
        }

        var audience = endpoint.GetLeftPart(UriPartial.Authority);
        var header = Base64Url.Encode(Encoding.UTF8.GetBytes("""{"typ":"JWT","alg":"ES256"}"""));
        var claims = Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience,
            ["exp"] = (now + lifetime).ToUnixTimeSeconds(),
            ["sub"] = subject,
        }));
        var signingInput = $"{header}.{claims}";

        using var signer = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = privateKey,
            Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] },
        });
        var signature = signer.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={signingInput}.{Base64Url.Encode(signature)}, k={keys.PublicKey}";
    }
}

internal static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string value)
    {
        // Subscription keys come from a browser and are untrusted: malformed input is an argument error, never a crash.
        try
        {
            var s = value.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("The value is not valid base64url.", nameof(value), ex);
        }
    }
}
