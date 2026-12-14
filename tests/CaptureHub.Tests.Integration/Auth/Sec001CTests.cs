using System.Net;
using CaptureHub.Tests.Integration.Support;
using Microsoft.EntityFrameworkCore;
using static CaptureHub.Tests.Integration.Support.AuthHarness;
using static CaptureHub.Tests.Integration.Auth.Sec001BTests;

namespace CaptureHub.Tests.Integration.Auth;

/// <summary>SEC-001-C: two sessions; change password; both old sessions become invalid and the new password works.</summary>
[Collection(PostgresCollection.Name)]
public sealed class Sec001CTests(PostgresFixture postgres)
{
    private const string NewPassword = "an entirely different passphrase";

    [Fact]
    public async Task SEC_001_C_changing_the_password_invalidates_every_session_and_the_new_password_works()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        var ownerId = await harness.CreateOwnerAsync("alice");

        // Two sessions: a laptop and a phone. Keep the raw cookie values so they can be replayed afterwards.
        using var laptop = harness.NewBrowser();
        using var phone = harness.NewBrowser();
        var (laptopLogin, laptopSession) = await laptop.LoginAsync("alice", StrongPassword);
        var (phoneLogin, _) = await phone.LoginAsync("alice", StrongPassword);
        var laptopCookie = CookieValue(SetCookie(laptopLogin, "__Host-capturehub")!);
        var phoneCookie = CookieValue(SetCookie(phoneLogin, "__Host-capturehub")!);
        Assert.NotNull(laptopSession);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/api/v1/auth/session")).StatusCode);

        // The laptop changes the password.
        using var change = await laptop.PostAsync(
            "/api/v1/auth/password",
            new { currentPassword = StrongPassword, newPassword = NewPassword },
            laptopSession.CsrfToken);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        // Both old sessions are dead: through the browsers and through replayed cookies.
        await Sec001ATests.AssertUnauthenticatedAsync(await laptop.GetAsync("/api/v1/auth/session"));
        await Sec001ATests.AssertUnauthenticatedAsync(await phone.GetAsync("/api/v1/auth/session"));
        foreach (var cookie in new[] { laptopCookie, phoneCookie })
        {
            using var replay = harness.ReplayCookie("__Host-capturehub", cookie);
            await Sec001ATests.AssertUnauthenticatedAsync(await replay.GetAsync("/api/v1/auth/session"));
        }

        await using (var db = harness.Db())
        {
            Assert.All(await db.OwnerSessions.AsNoTracking().Where(s => s.OwnerId == ownerId).ToListAsync(), s => Assert.NotNull(s.RevokedAt));
        }

        // The old password no longer works; the new one does and gets a fresh session.
        using var fresh = harness.NewBrowser();
        var (oldPassword, _) = await fresh.LoginAsync("alice", StrongPassword);
        await AssertProblemAsync(oldPassword, HttpStatusCode.Unauthorized, "invalid_credentials");
        var (newLogin, newSession) = await fresh.LoginAsync("alice", NewPassword);
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
        Assert.NotNull(newSession);
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/v1/auth/session")).StatusCode);
    }

    [Fact]
    public async Task SEC_001_C_changing_one_owners_password_leaves_another_owners_sessions_alone()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        await harness.CreateOwnerAsync("alice");
        await harness.CreateOwnerAsync("bob");
        using var alice = harness.NewBrowser();
        using var bob = harness.NewBrowser();
        var (_, aliceSession) = await alice.LoginAsync("alice", StrongPassword);
        await bob.LoginAsync("bob", StrongPassword);

        using var change = await alice.PostAsync("/api/v1/auth/password", new { currentPassword = StrongPassword, newPassword = NewPassword }, aliceSession!.CsrfToken);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync("/api/v1/auth/session")).StatusCode);
        using var bobCurrent = await bob.GetAsync("/api/v1/auth/session");
        Assert.Contains("bob", await bobCurrent.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SEC_001_C_a_wrong_current_password_changes_nothing_and_keeps_the_sessions()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        var (_, session) = await browser.LoginAsync("alice", StrongPassword);

        using var response = await browser.PostAsync("/api/v1/auth/password", new { currentPassword = "not my current password", newPassword = NewPassword }, session!.CsrfToken);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_current_password");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/auth/session")).StatusCode);
        using var other = harness.NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await other.LoginAsync("alice", StrongPassword)).Response.StatusCode);
    }

    [Fact]
    public async Task SEC_001_C_guessing_the_current_password_is_throttled_like_a_login()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        await harness.CreateOwnerAsync("alice");
        using var stolenSession = harness.NewBrowser();
        var (_, session) = await stolenSession.LoginAsync("alice", StrongPassword);

        for (var guess = 1; guess <= 5; guess++)
        {
            using var wrong = await stolenSession.PostAsync("/api/v1/auth/password", new { currentPassword = "guess number " + guess, newPassword = NewPassword }, session!.CsrfToken);
            await AssertProblemAsync(wrong, HttpStatusCode.UnprocessableEntity, "invalid_current_password");
        }

        // Even the right current password is refused while throttled.
        using var locked = await stolenSession.PostAsync("/api/v1/auth/password", new { currentPassword = StrongPassword, newPassword = NewPassword }, session!.CsrfToken);
        await AssertProblemAsync(locked, HttpStatusCode.TooManyRequests, "too_many_attempts");
        Assert.True(locked.Headers.Contains("Retry-After"));
    }

    [Theory]
    [InlineData("short one", "validation_failed", HttpStatusCode.UnprocessableEntity)]                          // under 14 characters
    [InlineData("alice-is-in-this-passphrase", "password_policy", HttpStatusCode.UnprocessableEntity)]           // contains the username
    [InlineData("correct horse battery staple", "password_policy", HttpStatusCode.UnprocessableEntity)]          // same as current
    public async Task SEC_001_C_a_weak_new_password_is_refused_and_nothing_changes(string candidate, string code, HttpStatusCode status)
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        var (_, session) = await browser.LoginAsync("alice", StrongPassword);

        using var response = await browser.PostAsync("/api/v1/auth/password", new { currentPassword = StrongPassword, newPassword = candidate }, session!.CsrfToken);

        await AssertProblemAsync(response, status, code);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/auth/session")).StatusCode);
    }

    [Fact]
    public async Task SEC_001_C_password_change_requires_a_signed_in_owner_and_never_accepts_an_owner_id()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        await harness.CreateOwnerAsync("alice");
        await harness.CreateOwnerAsync("bob");
        using var anonymous = harness.NewBrowser();
        var anonymousToken = await anonymous.GetCsrfAsync();

        using var unauthenticated = await anonymous.PostAsync("/api/v1/auth/password", new { currentPassword = StrongPassword, newPassword = NewPassword }, anonymousToken);
        await Sec001ATests.AssertUnauthenticatedAsync(unauthenticated);

        using var alice = harness.NewBrowser();
        var (_, session) = await alice.LoginAsync("alice", StrongPassword);
        using var targetingBob = await alice.PostRawAsync(
            "/api/v1/auth/password",
            $$"""{"ownerId":"{{Guid.NewGuid()}}","currentPassword":"{{StrongPassword}}","newPassword":"{{NewPassword}}"}""",
            session!.CsrfToken);
        await AssertProblemAsync(targetingBob, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task SEC_001_C_operator_reset_signs_everyone_out_clears_lockout_and_the_new_password_works()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000);
        var ownerId = await harness.CreateOwnerAsync("alice");
        using var signedIn = harness.NewBrowser();
        await signedIn.LoginAsync("alice", StrongPassword);

        using var attacker = harness.NewBrowser();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await attacker.LoginAsync("alice", "wrong " + attempt);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await attacker.LoginAsync("alice", StrongPassword)).Response.StatusCode);

        var (exit, output, error) = await harness.RunOwnerCliAsync("reset-password", "alice", NewPassword);

        Assert.True(exit == 0, error);
        Assert.DoesNotContain(NewPassword, output + error, StringComparison.Ordinal);
        await Sec001ATests.AssertUnauthenticatedAsync(await signedIn.GetAsync("/api/v1/auth/session"));
        await using (var db = harness.Db())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == ownerId);
            Assert.Null(user.LockoutEnd);
            Assert.Equal(0, user.AccessFailedCount);
            Assert.All(await db.OwnerSessions.AsNoTracking().Where(s => s.OwnerId == ownerId).ToListAsync(), s => Assert.NotNull(s.RevokedAt));
        }

        // The in-memory limiter of the running app still holds its 15-minute window (the CLI is another process);
        // once that passes, the new password signs in and the old one does not.
        harness.Clock.Advance(NodaTime.Duration.FromMinutes(16));
        using var fresh = harness.NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await fresh.LoginAsync("alice", NewPassword)).Response.StatusCode);
        using var other = harness.NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.LoginAsync("alice", StrongPassword)).Response.StatusCode);
    }
}
