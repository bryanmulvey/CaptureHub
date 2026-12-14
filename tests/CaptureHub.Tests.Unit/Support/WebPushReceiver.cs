using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace CaptureHub.Tests.Support;

/// <summary>
/// A user agent's side of Web Push, written separately from the sender from RFC 8291 section 3.4 and RFC 8188, using
/// only the base class library. It is the test oracle: it must itself decrypt the RFC's published vector.
/// Linked into the integration test project as well, so there is one copy.
/// </summary>
public static class WebPushReceiver
{
    public static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    public static string ToBase64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static ECDiffieHellman KeyFromPrivate(byte[] d, byte[] publicKey) => ECDiffieHellman.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        D = d,
        Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] },
    });

    public static string Decrypt(byte[] body, ECDiffieHellman uaKey, byte[] uaPublic, byte[] authSecret)
    {
        var salt = body[..16];
        var recordSize = (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4));
        var idLength = body[20];
        if (idLength != 65)
        {
            throw new InvalidOperationException($"unexpected key id length {idLength}");
        }

        var asPublic = body[21..(21 + idLength)];
        var ciphertext = body[(21 + idLength)..];
        if (recordSize < ciphertext.Length)
        {
            throw new InvalidOperationException("more than one record");
        }

        using var asKey = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] },
        });
        var ecdh = uaKey.DeriveRawSecretAgreement(asKey.PublicKey);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(uaPublic).Concat(asPublic).ToArray();
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdh, 32, authSecret, keyInfo);
        var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        var tag = ciphertext[^16..];
        var data = ciphertext[..^16];
        var plain = new byte[data.Length];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, data, tag, plain);
        var end = plain.Length - 1;
        while (end >= 0 && plain[end] == 0)
        {
            end--;
        }

        if (end < 0 || plain[end] != 2)
        {
            throw new InvalidOperationException("the last record must end with the 0x02 delimiter");
        }

        return Encoding.UTF8.GetString(plain, 0, end);
    }
}
