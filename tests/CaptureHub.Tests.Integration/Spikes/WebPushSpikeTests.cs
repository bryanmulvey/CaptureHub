using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaptureHub.Infrastructure.Push;
using CaptureHub.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CaptureHub.Tests.Integration.Spikes;

/// <summary>
/// T01 spike 5: Web Push sent over real HTTP to a fake local push service. The request is built by the production
/// <see cref="WebPushRequestFactory"/>, the fake service records exactly what arrives on the wire, and the independent
/// receiver (linked from the unit tests, checked against the RFC 8291 vector) decrypts it. Real browser push services
/// are not reachable from this environment, so manual test NOT-001-C stays BLOCKED.
/// </summary>
public sealed class WebPushSpikeTests
{
    private sealed record Received(string Path, Dictionary<string, string> Headers, byte[] Body);

    private sealed class FakePushService : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public List<Received> Requests { get; } = [];
        public Func<string, IResult> Respond { get; set; } = _ => Results.StatusCode(201);
        public string Origin { get; private set; } = "";

        private FakePushService(WebApplication app) => _app = app;

        public static async Task<FakePushService> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var service = new FakePushService(builder.Build());
            service._app.MapPost("/push/{id}", async (HttpContext context, string id) =>
            {
                using var ms = new MemoryStream();
                await context.Request.Body.CopyToAsync(ms);
                lock (service.Requests)
                {
                    service.Requests.Add(new Received(context.Request.Path, context.Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString()), ms.ToArray()));
                }

                return service.Respond(id);
            });
            await service._app.StartAsync();
            service.Origin = service._app.Urls.First();
            return service;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed record Subscriber(PushSubscriptionInfo Info, ECDiffieHellman Key, byte[] Public, byte[] Auth);

    private static Subscriber NewSubscriber(string endpoint)
    {
        var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var q = key.ExportParameters(false).Q;
        var publicKey = new byte[] { 4 }.Concat(q.X!).Concat(q.Y!).ToArray();
        var auth = RandomNumberGenerator.GetBytes(16);
        return new Subscriber(new PushSubscriptionInfo(new Uri(endpoint), WebPushReceiver.ToBase64Url(publicKey), WebPushReceiver.ToBase64Url(auth)), key, publicKey, auth);
    }

    private static async Task<HttpResponseMessage> SendAsync(Subscriber subscriber, VapidKeyPair vapid, string payload)
    {
        using var http = new HttpClient();
        using var request = WebPushRequestFactory.Create(subscriber.Info, Encoding.UTF8.GetBytes(payload), vapid, "mailto:ops@example.invalid", DateTimeOffset.UtcNow, TimeSpan.FromMinutes(30));
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task A_push_arrives_on_the_wire_as_standard_aes128gcm_with_vapid_and_decrypts_for_the_subscriber()
    {
        await using var service = await FakePushService.StartAsync();
        var subscriber = NewSubscriber($"{service.Origin}/push/abc");
        var vapid = Vapid.Generate();
        const string payload = """{"kind":"reminder","title":"Reminder due"}""";

        using var response = await SendAsync(subscriber, vapid, payload);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var received = Assert.Single(service.Requests);
        Assert.Equal("/push/abc", received.Path);
        Assert.Equal("aes128gcm", received.Headers["content-encoding"]);
        Assert.Equal("1800", received.Headers["ttl"]);
        Assert.Equal("normal", received.Headers["urgency"]);
        Assert.DoesNotContain("crypto-key", received.Headers.Keys); // the superseded aesgcm draft headers are absent
        Assert.DoesNotContain("encryption", received.Headers.Keys);
        Console.WriteLine($"SPIKE5 request headers on the wire: {string.Join(", ", received.Headers.Keys.Order())}");
        Assert.Equal(payload, WebPushReceiver.Decrypt(received.Body, subscriber.Key, subscriber.Public, subscriber.Auth));

        var authorization = received.Headers["authorization"];
        var token = authorization["vapid t=".Length..].Split(", ")[0].Split('.');
        var claims = JsonDocument.Parse(WebPushReceiver.FromBase64Url(token[1])).RootElement;
        Assert.Equal(service.Origin, claims.GetProperty("aud").GetString());
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    [InlineData(413)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Push_service_failures_arrive_as_plain_http_statuses_for_the_outbox_to_classify(int status)
    {
        await using var service = await FakePushService.StartAsync();
        service.Respond = _ => status == 429 ? Results.Json(new { }, statusCode: 429, contentType: "application/json") : Results.StatusCode(status);
        var subscriber = NewSubscriber($"{service.Origin}/push/gone");

        using var response = await SendAsync(subscriber, Vapid.Generate(), "{}");

        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.Single(service.Requests);
    }

    [Fact]
    public async Task Oversized_payloads_never_reach_the_network()
    {
        await using var service = await FakePushService.StartAsync();
        var subscriber = NewSubscriber($"{service.Origin}/push/x");

        await Assert.ThrowsAsync<ArgumentException>(() => SendAsync(subscriber, Vapid.Generate(), new string('a', WebPushEncryption.MaxPlaintextBytes + 1)));

        Assert.Empty(service.Requests);
    }
}
