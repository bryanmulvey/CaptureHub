using System.Net;
using System.Text.Json;
using CaptureHub.Tests.Integration.Support;
using Microsoft.EntityFrameworkCore;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Auth;

/// <summary>SEC-001-A: owner created via CLI; login with valid credentials and CSRF; logout; then Secure cookie, owner session, then 401.</summary>
[Collection(PostgresCollection.Name)]
public sealed class Sec001ATests(PostgresFixture postgres)
{
    private const string SessionCookie = "__Host-capturehub";

    [Fact]
    public async Task SEC_001_A_login_with_csrf_sets_a_secure_cookie_and_logout_ends_the_session()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        var ownerId = await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        // Bootstrap: the anti-CSRF cookie and token.
        using var csrfResponse = await browser.GetAsync("/api/v1/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, csrfResponse.StatusCode);
        var csrfCookie = Assert.IsType<string>(SetCookie(csrfResponse, "__Host-capturehub-csrf"));
        AssertCookieFlags(csrfCookie, sameSite: "strict");
        Assert.Contains("no-store", csrfResponse.Headers.CacheControl?.ToString());

        // Login with valid credentials and the CSRF header.
        var (login, session) = await browser.LoginAsync("alice", StrongPassword);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.NotNull(session);
        Assert.Equal(ownerId, session.OwnerId);
        Assert.Equal("alice", session.Username);
        Assert.False(string.IsNullOrEmpty(session.CsrfToken));

        var cookie = Assert.IsType<string>(SetCookie(login, SessionCookie));
        AssertCookieFlags(cookie, sameSite: "lax");
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);

        // The cookie references a server-side owner session row.
        await using (var db = harness.Db())
        {
            var row = await db.OwnerSessions.AsNoTracking().SingleAsync();
            Assert.Equal(ownerId, row.OwnerId);
            Assert.Null(row.RevokedAt);
        }

        // The signed-in owner can read their session, and a fresh CSRF token comes with it.
        using var current = await browser.GetAsync("/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        using (var body = JsonDocument.Parse(await current.Content.ReadAsStringAsync()))
        {
            Assert.Equal(ownerId, body.RootElement.GetProperty("ownerId").GetGuid());
            Assert.Equal("alice", body.RootElement.GetProperty("username").GetString());
            Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("csrfToken").GetString()));
        }

        // The token returned by login is bound to the new identity and authorizes a write.
        using var logout = await browser.PostAsync("/api/v1/auth/logout", null, session.CsrfToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // After logout: 401, from the browser and from a replay of the stolen cookie value.
        using var after = await browser.GetAsync("/api/v1/auth/session");
        await AssertUnauthenticatedAsync(after);
        using var replay = harness.ReplayCookie(SessionCookie, CookieValue(cookie));
        using var replayed = await replay.GetAsync("/api/v1/auth/session");
        await AssertUnauthenticatedAsync(replayed);

        await using var verify = harness.Db();
        Assert.NotNull((await verify.OwnerSessions.AsNoTracking().SingleAsync()).RevokedAt);
    }

    [Fact]
    public async Task SEC_001_A_session_endpoint_without_login_is_401_problem_json()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        using var browser = harness.NewBrowser();

        using var response = await browser.GetAsync("/api/v1/auth/session");
        await AssertUnauthenticatedAsync(response);
        Assert.Null(SetCookie(response, SessionCookie));
    }

    [Fact]
    public async Task SEC_001_A_a_new_login_in_the_same_browser_rotates_the_session()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        var (first, _) = await browser.LoginAsync("alice", StrongPassword);
        var firstCookie = CookieValue(Assert.IsType<string>(SetCookie(first, SessionCookie)));
        var (second, _) = await browser.LoginAsync("alice", StrongPassword);
        var secondCookie = CookieValue(Assert.IsType<string>(SetCookie(second, SessionCookie)));
        Assert.NotEqual(firstCookie, secondCookie);

        using var oldCookie = harness.ReplayCookie(SessionCookie, firstCookie);
        using var stale = await oldCookie.GetAsync("/api/v1/auth/session");
        await AssertUnauthenticatedAsync(stale);
        using var newCookie = harness.ReplayCookie(SessionCookie, secondCookie);
        using var fresh = await newCookie.GetAsync("/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
    }

    [Fact]
    public async Task SEC_001_A_idle_timeout_is_12_hours_sliding_and_absolute_timeout_is_7_days()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");

        // Idle: no request for just over 12 hours ends the session.
        using (var idle = harness.NewBrowser())
        {
            await idle.LoginAsync("alice", StrongPassword);
            harness.Clock.Advance(NodaTime.Duration.FromHours(11));
            using var stillValid = await idle.GetAsync("/api/v1/auth/session");
            Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);

            harness.Clock.Advance(NodaTime.Duration.FromHours(12) + NodaTime.Duration.FromMinutes(1));
            using var expired = await idle.GetAsync("/api/v1/auth/session");
            await AssertUnauthenticatedAsync(expired);
        }

        // Sliding keeps an active session alive: a request every 11 hours for 6.9 days never hits the idle limit.
        using var active = harness.NewBrowser();
        await active.LoginAsync("alice", StrongPassword);
        for (var step = 1; step <= 15; step++)
        {
            harness.Clock.Advance(NodaTime.Duration.FromHours(11));
            using var response = await active.GetAsync("/api/v1/auth/session");
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"step {step} ({step * 11} hours in)");
        }

        // 176 hours (7.3 days) after login the absolute limit ends it, though the last request was only 11 hours ago.
        harness.Clock.Advance(NodaTime.Duration.FromHours(11));
        using var afterAbsolute = await active.GetAsync("/api/v1/auth/session");
        await AssertUnauthenticatedAsync(afterAbsolute);
    }

    private static void AssertCookieFlags(string setCookie, string sameSite)
    {
        var flags = setCookie.Split(';').Select(p => p.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("secure", flags);
        Assert.Contains("httponly", flags);
        Assert.Contains($"samesite={sameSite}", flags);
        Assert.Contains("path=/", flags);
        Assert.DoesNotContain(flags, f => f.StartsWith("domain=", StringComparison.Ordinal)); // __Host- rule
    }

    internal static async Task AssertUnauthenticatedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var problem = await ReadProblemAsync(response);
        Assert.Equal("unauthenticated", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(401, problem.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.RootElement.GetProperty("traceId").GetString()));
    }
}
