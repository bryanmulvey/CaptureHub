using System.Security.Cryptography;
using System.Text;

namespace CaptureHub.Application.Security;

/// <summary>
/// The shape of a personal access token: <c>ch_&lt;prefix&gt;_&lt;secret&gt;</c> (spec 08). The prefix is public and only finds
/// the row; the secret is 256 bits of randomness, so a plain SHA-256 of it is a sound stored form (no password-style
/// stretching is needed for high-entropy secrets). Minting UI and endpoints arrive in T14; the format lives here so that
/// authentication and the tests that stand in for minting agree on it.
/// </summary>
public static class ApiTokenFormat
{
    public const string Marker = "ch_";
    public const int PrefixLength = 8;
    public const int SecretBytes = 32;

    /// <summary>"ch_" + 8 hex + "_" + 43 base64url characters (32 bytes, no padding).</summary>
    public const int TokenLength = 3 + PrefixLength + 1 + 43;

    public sealed record Minted(string Token, string Prefix, byte[] Hash);

    public static Minted Mint()
    {
        var prefix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(PrefixLength / 2));
        var secret = Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));
        return new Minted(Marker + prefix + "_" + secret, prefix, Hash(secret));
    }

    /// <summary>Splits a presented token into its public prefix and secret. Anything not exactly the right shape is rejected.</summary>
    public static bool TryParse(string? presented, out string prefix, out string secret)
    {
        prefix = string.Empty;
        secret = string.Empty;
        if (presented is not { Length: TokenLength } token || !token.StartsWith(Marker, StringComparison.Ordinal) || token[Marker.Length + PrefixLength] != '_')
        {
            return false;
        }

        var candidatePrefix = token.Substring(Marker.Length, PrefixLength);
        var candidateSecret = token[(Marker.Length + PrefixLength + 1)..];
        if (!candidatePrefix.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')) || !candidateSecret.All(IsBase64UrlChar))
        {
            return false;
        }

        prefix = candidatePrefix;
        secret = candidateSecret;
        return true;
    }

    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.ASCII.GetBytes(secret));

    private static bool IsBase64UrlChar(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
