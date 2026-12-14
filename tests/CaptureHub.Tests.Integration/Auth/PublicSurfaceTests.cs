using System.Net;
using CaptureHub.Tests.Integration.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Auth;

/// <summary>Deny by default (AGENTS.md): the set of endpoints reachable without a session is explicit and reviewed.</summary>
[Collection(PostgresCollection.Name)]
public sealed class PublicSurfaceTests(PostgresFixture postgres)
{
    /// <summary>Everything an anonymous caller may reach. Adding an anonymous endpoint means changing this list on purpose.</summary>
    private static readonly string[] AnonymousRoutes =
    [
        "/health/live",
        "/health/ready",
        "/share-target",
        "/api/v1/auth/csrf",
        "/api/v1/auth/login",
        "{*path:nonfile}", // SPA shell and JSON 404 for unknown paths
    ];

    [Fact]
    public async Task SEC_001_B_only_the_reviewed_endpoints_allow_anonymous_access_and_the_rest_require_a_session()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        var endpoints = harness.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.NotEmpty(endpoints);

        var anonymous = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => e.RoutePattern.RawText!)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(AnonymousRoutes.Order(StringComparer.Ordinal).ToList(), anonymous);

        // Every other endpoint is covered by the fallback policy (authenticated user required), and says so in its metadata.
        var policyProvider = harness.Host.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var fallback = await policyProvider.GetFallbackPolicyAsync();
        Assert.NotNull(fallback);
        Assert.Contains(fallback.Requirements, r => r is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public async Task SEC_001_B_auth_responses_are_never_cacheable()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        using var csrf = await browser.GetAsync("/api/v1/auth/csrf");
        var (login, _) = await browser.LoginAsync("alice", StrongPassword);
        using var session = await browser.GetAsync("/api/v1/auth/session");

        foreach (var response in new[] { csrf, login, session })
        {
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task The_share_target_fallback_is_reachable_without_a_session_and_saves_nothing()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        using var browser = harness.NewBrowser();
        using var content = new MultipartFormDataContent { { new StringContent("shared text"), "text" } };

        using var response = await browser.SendAsync(HttpMethod.Post, "/share-target", content, csrf: null, origin: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Nothing was saved", body, StringComparison.Ordinal);
        Assert.DoesNotContain("shared text", body, StringComparison.Ordinal); // never echoes what was posted
    }

    [Fact]
    public async Task Unknown_server_paths_are_json_404s_for_anonymous_callers_and_health_stays_open()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        using var browser = harness.NewBrowser();

        using var unknown = await browser.GetAsync("/api/v1/nothing-here");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("application/problem+json", unknown.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/health/ready")).StatusCode);
    }
}
