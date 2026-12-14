using System.Net;
using CaptureHub.Host.Configuration;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CaptureHub.Tests.Unit;

public sealed class HttpMiddlewareTests
{
    [Theory]
    [InlineData("abc12345", true)]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("short", false)]
    [InlineData("has space in it", false)]
    [InlineData("<script>alert(1)</script>", false)]
    [InlineData("line\r\nbreak-injection", false)]
    public void Request_id_is_accepted_only_when_short_and_safe(string incoming, bool accepted)
    {
        var resolved = RequestIdMiddleware.Resolve(incoming);
        Assert.Equal(accepted, resolved == incoming);
        Assert.Matches("^[A-Za-z0-9._-]{8,64}$", resolved);
    }

    [Fact]
    public void Request_id_is_generated_when_absent() => Assert.Matches("^[0-9a-f]{32}$", RequestIdMiddleware.Resolve(null));

    private static AppSettings Settings(bool production) => new()
    {
        PublicOrigin = new Uri("https://capture.example.org"),
        DataRoot = "/data",
        IsProduction = production,
    };

    private static async Task<(int Status, bool NextCalled)> Call(AppSettings settings, string host, string path, IPAddress? remote)
    {
        var nextCalled = false;
        var middleware = new HostGuardMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, settings);
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = remote;
        context.Response.Body = new MemoryStream();
        context.RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider();
        await middleware.InvokeAsync(context);
        return (context.Response.StatusCode, nextCalled);
    }

    [Fact]
    public async Task Host_guard_allows_the_public_host_and_rejects_others_in_production()
    {
        Assert.True((await Call(Settings(true), "capture.example.org", "/api/v1/notes", IPAddress.Parse("10.0.0.9"))).NextCalled);
        var wrong = await Call(Settings(true), "evil.example.net", "/api/v1/notes", IPAddress.Parse("10.0.0.9"));
        Assert.False(wrong.NextCalled);
        Assert.Equal(400, wrong.Status);
        Assert.False((await Call(Settings(true), "localhost", "/api/v1/notes", IPAddress.Loopback)).NextCalled);
    }

    [Fact]
    public async Task Host_guard_exempts_only_loopback_health_probes()
    {
        Assert.True((await Call(Settings(true), "localhost:8080", "/health/ready", IPAddress.Loopback)).NextCalled);
        Assert.False((await Call(Settings(true), "localhost:8080", "/health/ready", IPAddress.Parse("10.0.0.9"))).NextCalled);
        Assert.False((await Call(Settings(true), "localhost:8080", "/api/v1/notes", IPAddress.Loopback)).NextCalled);
    }

    [Fact]
    public async Task Host_guard_allows_localhost_names_outside_production()
    {
        Assert.True((await Call(Settings(false), "localhost:5080", "/capture", IPAddress.Loopback)).NextCalled);
    }
}

public sealed class ProblemStatusTests
{
    [Theory]
    [InlineData(400, "invalid_request")]
    [InlineData(401, "unauthenticated")]
    [InlineData(403, "forbidden")]
    [InlineData(404, "not_found")]
    [InlineData(405, "method_not_allowed")]
    [InlineData(413, "payload_too_large")]
    [InlineData(415, "unsupported_media_type")]
    [InlineData(429, "too_many_attempts")]
    [InlineData(500, "internal_error")]
    [InlineData(503, "service_unavailable")]
    [InlineData(409, "conflict")]
    [InlineData(412, "precondition_failed")]
    [InlineData(422, "validation_failed")]
    [InlineData(428, "precondition_required")]
    [InlineData(507, "quota_exceeded")]
    [InlineData(418, "request_failed")]
    public void A_bare_status_maps_to_a_stable_machine_code(int status, string code) =>
        Assert.Equal(code, CaptureHub.Host.Http.Problems.ForStatus(status).Code);
}
