using System.Net;
using CaptureHub.Tests.Integration.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Auth;

/// <summary>
/// Regression: the anti-CSRF system throws on a plain-http request when its cookie must be Secure, which made /auth/csrf a
/// 500 on the localhost dev origin and behind a proxy whose forwarded headers are not trusted.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AuthSchemeTests(PostgresFixture postgres)
{
    [Fact]
    public async Task SEC_001_A_csrf_bootstrap_works_when_an_https_public_origin_is_reached_over_plain_http()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync(), publicOrigin: "https://capture.example.org");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://capture.example.org") });

        using var response = await client.GetAsync("/api/v1/auth/csrf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.IsType<string>(SetCookie(response, "__Host-capturehub-csrf"));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SEC_001_A_csrf_bootstrap_works_on_the_http_localhost_development_origin()
    {
        await using var factory = new HostFactory(await postgres.CreateMigratedDatabaseAsync(), publicOrigin: "http://localhost:5081");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost:5081") });

        using var response = await client.GetAsync("/api/v1/auth/csrf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // No __Host- prefix here: browsers reject that prefix on a cookie without Secure, and plain http cannot carry Secure.
        var cookie = Assert.IsType<string>(SetCookie(response, "capturehub-csrf"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }
}
