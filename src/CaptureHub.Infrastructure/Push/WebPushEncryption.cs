using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace CaptureHub.Infrastructure.Push;

/// <summary>
/// Web Push message encryption, RFC 8291 with the aes128gcm content coding of RFC 8188, on the base class library only.
/// Written instead of using a package because the candidate library emits the superseded <c>aesgcm</c> draft coding
/// (see docs/decisions/spike-05-web-push.md). Checked against the RFC 8291 appendix A vector and an independent receiver.
/// </summary>
public static class WebPushEncryption
{
    public const int PublicKeyLength = 65;
    public const int AuthSecretLength = 16;
    private const int SaltLength = 16;
    private const int RecordSize = 4096;
    private const int HeaderLength = SaltLength + 4 + 1 + PublicKeyLength;
    private const int TagLength = 16;

    /// <summary>Largest plaintext that fits one 4096 byte record, the minimum every push service must accept.</summary>
    public const int MaxPlaintextBytes = RecordSize - HeaderLength - TagLength - 1;

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> for one subscription. <paramref name="applicationServerKey"/> and
    /// <paramref name="salt"/> exist only so the RFC test vector can be reproduced; production callers pass neither,
    /// which generates a fresh ephemeral key and a random salt for every message.
    /// </summary>
    public static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> userAgentPublicKey,
        ReadOnlySpan<byte> authSecret,
        ECDiffieHellman? applicationServerKey = null,
        ReadOnlySpan<byte> salt = default)
    {
        if (userAgentPublicKey.Length != PublicKeyLength || userAgentPublicKey[0] != 0x04)
        {
            throw new ArgumentException("The subscription key must be a 65 byte uncompressed P-256 point.", nameof(userAgentPublicKey));
        }

        if (authSecret.Length != AuthSecretLength)
        {
            throw new ArgumentException("The subscription auth secret must be 16 bytes.", nameof(authSecret));
        }

        if (plaintext.Length > MaxPlaintextBytes)
        {
            throw new ArgumentException($"The payload is limited to {MaxPlaintextBytes} bytes.", nameof(plaintext));
        }

        if (!salt.IsEmpty && salt.Length != SaltLength)
        {
            throw new ArgumentException("The salt must be 16 bytes.", nameof(salt));
        }

        var ownsKey = applicationServerKey is null;
        var asKey = applicationServerKey ?? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            var asPublic = UncompressedPublicKey(asKey);
            using var uaKey = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = userAgentPublicKey[1..33].ToArray(), Y = userAgentPublicKey[33..65].ToArray() },
            });
            var sharedSecret = asKey.DeriveRawSecretAgreement(uaKey.PublicKey);

            var messageSalt = salt.IsEmpty ? RandomNumberGenerator.GetBytes(SaltLength) : salt.ToArray();
            var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), userAgentPublicKey.ToArray(), asPublic);
            var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, 32, authSecret.ToArray(), keyInfo);
            var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, messageSalt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
            var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, messageSalt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

            // A single, final record: plaintext followed by the 0x02 delimiter, no padding.
            var record = new byte[plaintext.Length + 1];
            plaintext.CopyTo(record);
            record[^1] = 0x02;

            var output = new byte[HeaderLength + record.Length + TagLength];
            messageSalt.CopyTo(output, 0);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(SaltLength, 4), RecordSize);
            output[SaltLength + 4] = PublicKeyLength;
            asPublic.CopyTo(output, SaltLength + 5);

            using var aes = new AesGcm(cek, TagLength);
            aes.Encrypt(nonce, record, output.AsSpan(HeaderLength, record.Length), output.AsSpan(HeaderLength + record.Length, TagLength));
            return output;
        }
        finally
        {
            if (ownsKey)
            {
                asKey.Dispose();
            }
        }
    }

    internal static byte[] UncompressedPublicKey(ECDiffieHellman key)
    {
        var point = key.ExportParameters(false).Q;
        return Concat([0x04], point.X!, point.Y!);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}
