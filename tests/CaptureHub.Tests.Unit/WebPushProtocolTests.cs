using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaptureHub.Infrastructure.Push;
using CaptureHub.Tests.Support;

namespace CaptureHub.Tests.Unit;

/// <summary>T01 spike 5 and groundwork for T12: Web Push encryption and VAPID, checked against the RFCs, not against themselves.</summary>
public sealed class WebPushProtocolTests
{
    // RFC 8291 appendix A.
    private const string UaPrivate = "q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94";
    private const string UaPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string AuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string AsPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string AsPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string Salt = "DGv6ra1nlYgDCS1FRnbzlw";
    private const string Plaintext = "When I grow up, I want to be a watermelon";
    private const string ExpectedBody =
        "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    private static byte[] B(string value) => WebPushReceiver.FromBase64Url(value);

    [Fact]
    public void Receiver_oracle_decrypts_the_rfc8291_vector()
    {
        using var ua = WebPushReceiver.KeyFromPrivate(B(UaPrivate), B(UaPublic));
        Assert.Equal(Plaintext, WebPushReceiver.Decrypt(B(ExpectedBody), ua, B(UaPublic), B(AuthSecret)));
    }

    [Fact]
    public void Sender_reproduces_the_rfc8291_vector_byte_for_byte()
    {
        using var asKey = WebPushReceiver.KeyFromPrivate(B(AsPrivate), B(AsPublic));
        var body = WebPushEncryption.Encrypt(Encoding.UTF8.GetBytes(Plaintext), B(UaPublic), B(AuthSecret), asKey, B(Salt));
        Assert.Equal(ExpectedBody, WebPushReceiver.ToBase64Url(body));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(WebPushEncryption.MaxPlaintextBytes)]
    public void Random_keys_round_trip_through_the_independent_receiver(int length)
    {
        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPublic = WebPushEncryption_PublicKey(ua);
        var auth = RandomNumberGenerator.GetBytes(16);
        var payload = new string('x', length);

        var first = WebPushEncryption.Encrypt(Encoding.UTF8.GetBytes(payload), uaPublic, auth);
        var second = WebPushEncryption.Encrypt(Encoding.UTF8.GetBytes(payload), uaPublic, auth);

        Assert.Equal(payload, WebPushReceiver.Decrypt(first, ua, uaPublic, auth));
        Assert.Equal(payload, WebPushReceiver.Decrypt(second, ua, uaPublic, auth));
        Assert.NotEqual(first, second); // fresh ephemeral key and salt per message
        Assert.True(first.Length <= 4096, "must fit the 4096 bytes every push service accepts");
    }

    [Fact]
    public void Wrong_auth_secret_or_tampering_fails_closed()
    {
        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPublic = WebPushEncryption_PublicKey(ua);
        var auth = RandomNumberGenerator.GetBytes(16);
        var body = WebPushEncryption.Encrypt("secret"u8, uaPublic, auth);

        Assert.ThrowsAny<CryptographicException>(() => WebPushReceiver.Decrypt(body, ua, uaPublic, RandomNumberGenerator.GetBytes(16)));
        var tampered = (byte[])body.Clone();
        tampered[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => WebPushReceiver.Decrypt(tampered, ua, uaPublic, auth));
    }

    [Fact]
    public void Inputs_are_validated_before_any_crypto()
    {
        var key = new byte[65];
        key[0] = 4;
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt("x"u8, new byte[64], new byte[16]));
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt("x"u8, new byte[65], new byte[16])); // not 0x04
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt("x"u8, key, new byte[15]));
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt(new byte[WebPushEncryption.MaxPlaintextBytes + 1], key, new byte[16]));
    }

    [Fact]
    public void Vapid_header_is_rfc8292_with_a_verifiable_es256_token_scoped_to_the_push_service_origin()
    {
        var keys = Vapid.Generate();
        var now = DateTimeOffset.Parse("2026-12-14T12:00:00Z");

        var header = Vapid.CreateAuthorizationHeader(new Uri("https://push.example.invalid:8443/wpush/v2/abc?x=1"), "mailto:ops@example.invalid", now, TimeSpan.FromHours(12), keys);

        Assert.StartsWith("vapid t=", header);
        var parts = header["vapid ".Length..].Split(", ").Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal(keys.PublicKey, parts["k"]);
        var jwt = parts["t"].Split('.');
        Assert.Equal("ES256", JsonDocument.Parse(B(jwt[0])).RootElement.GetProperty("alg").GetString());
        var claims = JsonDocument.Parse(B(jwt[1])).RootElement;
        Assert.Equal("https://push.example.invalid:8443", claims.GetProperty("aud").GetString());
        Assert.Equal("mailto:ops@example.invalid", claims.GetProperty("sub").GetString());
        Assert.Equal(now.AddHours(12).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());

        var publicKey = B(keys.PublicKey);
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] } });
        var signature = B(jwt[2]);
        Assert.Equal(64, signature.Length);
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.False(verifier.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}x"), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void Vapid_rejects_bad_subjects_lifetimes_endpoints_and_keys()
    {
        var keys = Vapid.Generate();
        var endpoint = new Uri("https://push.example.invalid/x");
        var now = DateTimeOffset.UnixEpoch;
        Assert.Throws<ArgumentException>(() => Vapid.CreateAuthorizationHeader(endpoint, "ops@example.invalid", now, TimeSpan.FromHours(1), keys));
        Assert.Throws<ArgumentOutOfRangeException>(() => Vapid.CreateAuthorizationHeader(endpoint, "mailto:a@b.invalid", now, TimeSpan.FromHours(25), keys));
        Assert.Throws<ArgumentOutOfRangeException>(() => Vapid.CreateAuthorizationHeader(endpoint, "mailto:a@b.invalid", now, TimeSpan.Zero, keys));
        Assert.Throws<ArgumentException>(() => Vapid.CreateAuthorizationHeader(new Uri("ftp://push.example.invalid/x"), "mailto:a@b.invalid", now, TimeSpan.FromHours(1), keys));
        Assert.Throws<ArgumentException>(() => Vapid.CreateAuthorizationHeader(endpoint, "mailto:a@b.invalid", now, TimeSpan.FromHours(1), new VapidKeyPair("short", keys.PrivateKey)));
    }

    [Theory]
    [InlineData("!!!not base64!!!", "AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", "short")]
    [InlineData("", "")]
    public void Request_factory_rejects_malformed_subscription_keys_with_an_argument_error(string p256dh, string auth)
    {
        var subscription = new PushSubscriptionInfo(new Uri("https://push.example.invalid/send/abc"), p256dh, auth);
        Assert.Throws<ArgumentException>(() => WebPushRequestFactory.Create(subscription, "x"u8, Vapid.Generate(), "mailto:ops@example.invalid", DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Request_factory_builds_a_standard_push_request()
    {
        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPublic = WebPushEncryption_PublicKey(ua);
        var auth = RandomNumberGenerator.GetBytes(16);
        var subscription = new PushSubscriptionInfo(new Uri("https://push.example.invalid/send/abc"), WebPushReceiver.ToBase64Url(uaPublic), WebPushReceiver.ToBase64Url(auth));

        using var request = WebPushRequestFactory.Create(subscription, """{"kind":"reminder"}"""u8, Vapid.Generate(), "mailto:ops@example.invalid", DateTimeOffset.UtcNow, TimeSpan.FromMinutes(10), PushUrgency.High);

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(["aes128gcm"], request.Content!.Headers.ContentEncoding);
        Assert.Equal("application/octet-stream", request.Content.Headers.ContentType!.MediaType);
        Assert.Equal("600", Assert.Single(request.Headers.GetValues("TTL")));
        Assert.Equal("high", Assert.Single(request.Headers.GetValues("Urgency")));
        Assert.StartsWith("vapid t=", Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.Equal("""{"kind":"reminder"}""", WebPushReceiver.Decrypt(await request.Content.ReadAsByteArrayAsync(), ua, uaPublic, auth));
    }

    private static byte[] WebPushEncryption_PublicKey(ECDiffieHellman key)
    {
        var q = key.ExportParameters(false).Q;
        return new byte[] { 4 }.Concat(q.X!).Concat(q.Y!).ToArray();
    }
}
