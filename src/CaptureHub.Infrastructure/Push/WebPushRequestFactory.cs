using System.Net.Http.Headers;

namespace CaptureHub.Infrastructure.Push;

/// <summary>A browser push subscription as the browser reports it. Keys are base64url.</summary>
public sealed record PushSubscriptionInfo(Uri Endpoint, string P256dh, string Auth);

public enum PushUrgency
{
    VeryLow,
    Low,
    Normal,
    High,
}

/// <summary>Builds the HTTP request of RFC 8030 (push), RFC 8291 (encryption) and RFC 8292 (VAPID). It sends nothing.</summary>
public static class WebPushRequestFactory
{
    public static HttpRequestMessage Create(
        PushSubscriptionInfo subscription,
        ReadOnlySpan<byte> payload,
        VapidKeyPair vapidKeys,
        string vapidSubject,
        DateTimeOffset now,
        TimeSpan timeToLive,
        PushUrgency urgency = PushUrgency.Normal)
    {
        if (timeToLive < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeToLive));
        }

        var body = WebPushEncryption.Encrypt(payload, Base64Url.Decode(subscription.P256dh), Base64Url.Decode(subscription.Auth));
        var request = new HttpRequestMessage(HttpMethod.Post, subscription.Endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization", Vapid.CreateAuthorizationHeader(subscription.Endpoint, vapidSubject, now, Vapid.MaxLifetime / 2, vapidKeys));
        request.Headers.TryAddWithoutValidation("TTL", ((long)timeToLive.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Urgency", urgency switch
        {
            PushUrgency.VeryLow => "very-low",
            PushUrgency.Low => "low",
            PushUrgency.High => "high",
            _ => "normal",
        });
        return request;
    }
}
