using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CaptureHub.Tests.Integration.Support;
using Microsoft.EntityFrameworkCore;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Auth;

/// <summary>SEC-001-B: repeated wrong passwords and omitted CSRF give generic errors, lockout/rate limit, and CSRF writes are denied.</summary>
[Collection(PostgresCollection.Name)]
public sealed class Sec001BTests(PostgresFixture postgres)
{
    // ---- CSRF and Origin ----

    [Fact]
    public async Task SEC_001_B_login_without_a_csrf_header_is_denied_and_creates_no_session()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        await browser.GetCsrfAsync(); // the cookie exists; only the header is missing

        using var response = await browser.PostAsync("/api/v1/auth/login", new { username = "alice", password = StrongPassword }, csrf: null);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "csrf_invalid");
        Assert.Null(SetCookie(response, "__Host-capturehub"));
        await using var db = harness.Db();
        Assert.Empty(await db.OwnerSessions.ToListAsync());
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("")]
    [InlineData("CfDJ8-not-a-real-token")]
    public async Task SEC_001_B_login_with_a_wrong_csrf_token_is_denied(string token)
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        await browser.GetCsrfAsync();

        using var response = await browser.PostAsync("/api/v1/auth/login", new { username = "alice", password = StrongPassword }, token);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "csrf_invalid");
    }

    [Fact]
    public async Task SEC_001_B_a_token_issued_to_another_browser_is_denied()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var attacker = harness.NewBrowser();
        using var victim = harness.NewBrowser();
        var attackerToken = await attacker.GetCsrfAsync();
        await victim.GetCsrfAsync();

        using var response = await victim.PostAsync("/api/v1/auth/login", new { username = "alice", password = StrongPassword }, attackerToken);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "csrf_invalid");
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost")]            // wrong scheme for the public origin
    [InlineData("https://localhost:8443")]      // wrong port
    [InlineData("null")]
    public async Task SEC_001_B_a_cross_origin_Origin_header_is_denied_even_with_a_valid_token(string origin)
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        var token = await browser.GetCsrfAsync();

        using var response = await browser.PostAsync("/api/v1/auth/login", new { username = "alice", password = StrongPassword }, token, origin);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "origin_not_allowed");
        Assert.Null(SetCookie(response, "__Host-capturehub"));
    }

    [Fact]
    public async Task SEC_001_B_a_request_without_an_Origin_header_is_judged_on_the_token_alone()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        var token = await browser.GetCsrfAsync();

        using var response = await browser.PostAsync("/api/v1/auth/login", new { username = "alice", password = StrongPassword }, token, origin: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // non-browser clients (CLI, scripts) send no Origin
    }

    [Fact]
    public async Task SEC_001_B_signed_in_writes_without_csrf_are_denied_and_the_session_survives()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        await browser.LoginAsync("alice", StrongPassword);

        using var logout = await browser.PostAsync("/api/v1/auth/logout", null, csrf: null);
        using var password = await browser.PostAsync("/api/v1/auth/password", new { currentPassword = StrongPassword, newPassword = "another long passphrase" }, csrf: null);

        await AssertProblemAsync(logout, HttpStatusCode.Forbidden, "csrf_invalid");
        await AssertProblemAsync(password, HttpStatusCode.Forbidden, "csrf_invalid");
        using var stillSignedIn = await browser.GetAsync("/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.OK, stillSignedIn.StatusCode);
        // The password did not change.
        using var other = harness.NewBrowser();
        var (relogin, _) = await other.LoginAsync("alice", StrongPassword);
        Assert.Equal(HttpStatusCode.OK, relogin.StatusCode);
    }

    [Fact]
    public async Task SEC_001_B_the_anonymous_token_cannot_authorize_a_signed_in_write()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        var anonymousToken = await browser.GetCsrfAsync();
        var (_, session) = await browser.LoginAsync("alice", StrongPassword);
        Assert.NotNull(session);

        using var withOld = await browser.PostAsync("/api/v1/auth/logout", null, anonymousToken);
        await AssertProblemAsync(withOld, HttpStatusCode.Forbidden, "csrf_invalid");

        using var withNew = await browser.PostAsync("/api/v1/auth/logout", null, session.CsrfToken);
        Assert.Equal(HttpStatusCode.NoContent, withNew.StatusCode);
    }

    [Fact]
    public async Task SEC_001_B_form_encoded_posts_never_log_anyone_in_or_get_parsed_for_a_token()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        await browser.GetCsrfAsync();

        // A cross-site HTML form can only send form encodings. The login route only consumes JSON, so it does not match.
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = "alice", ["password"] = StrongPassword });
        using var login = await browser.SendAsync(HttpMethod.Post, "/api/v1/auth/login", content, csrf: null, origin: Origin);
        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
        Assert.Null(SetCookie(login, "__Host-capturehub"));
        await using var db = harness.Db();
        Assert.Empty(await db.OwnerSessions.ToListAsync());

        // A signed-in logout (no body) does match; a form-encoded forgery is refused before any form parsing.
        var (_, session) = await browser.LoginAsync("alice", StrongPassword);
        Assert.NotNull(session);
        using var forgedLogout = await browser.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = session.CsrfToken }),
            csrf: null,
            origin: Origin);
        await AssertProblemAsync(forgedLogout, HttpStatusCode.Forbidden, "csrf_invalid");
        using var stillSignedIn = await browser.GetAsync("/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.OK, stillSignedIn.StatusCode);
    }

    // ---- Generic errors, lockout, rate limit ----

    [Fact]
    public async Task SEC_001_B_wrong_password_and_unknown_user_give_the_same_generic_error()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        var (wrongPassword, _) = await browser.LoginAsync("alice", "not the right password");
        var (unknownUser, _) = await browser.LoginAsync("nobody-here", "not the right password");

        Assert.Equal(await NormalizedBodyAsync(wrongPassword), await NormalizedBodyAsync(unknownUser));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        using var problem = JsonDocument.Parse(await wrongPassword.Content.ReadAsStringAsync());
        Assert.Equal("invalid_credentials", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal("Invalid username or password", problem.RootElement.GetProperty("title").GetString());
        Assert.Null(SetCookie(wrongPassword, "__Host-capturehub"));
        Assert.Null(SetCookie(unknownUser, "__Host-capturehub"));
    }

    [Fact]
    public async Task SEC_001_B_an_unknown_username_costs_about_as_much_time_as_a_wrong_password()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        await browser.LoginAsync("someone-else", "warm up the hasher"); // JIT and first-use costs out of the way

        var known = new List<long>();
        var unknown = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            known.Add(await TimeAsync(browser, "alice", "wrong password " + i));
            unknown.Add(await TimeAsync(browser, "nobody-" + i, "wrong password " + i));
            harness.Clock.Advance(NodaTime.Duration.FromMinutes(20)); // stay clear of the lockout window
        }

        known.Sort();
        unknown.Sort();
        // A skipped hash would be a few milliseconds against hundreds; allow generous noise.
        Assert.True(unknown[1] * 2 >= known[1], $"unknown {unknown[1]} ms vs known {known[1]} ms (median of 3)");
    }

    [Fact]
    public async Task SEC_001_B_five_wrong_passwords_lock_the_account_even_for_the_right_password()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        var ownerId = await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var (wrong, _) = await browser.LoginAsync("alice", "definitely wrong " + attempt);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var (locked, session) = await browser.LoginAsync("alice", StrongPassword);
        Assert.Null(session);
        await AssertProblemAsync(locked, HttpStatusCode.TooManyRequests, "too_many_attempts");
        var retryAfter = int.Parse(locked.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(retryAfter, 1, 15 * 60);

        // The persistent layer recorded it too, so a restart does not reset the lockout.
        await using var db = harness.Db();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == ownerId);
        Assert.NotNull(user.LockoutEnd);
        Assert.True(user.LockoutEnd > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task SEC_001_B_an_unknown_username_is_locked_out_in_exactly_the_same_way()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var (wrong, _) = await browser.LoginAsync("nobody-here", "definitely wrong " + attempt);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var (locked, _) = await browser.LoginAsync("nobody-here", "definitely wrong 6");
        await AssertProblemAsync(locked, HttpStatusCode.TooManyRequests, "too_many_attempts");
        Assert.True(locked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task SEC_001_B_the_lockout_ends_after_fifteen_minutes_and_the_right_password_works_again()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        var ownerId = await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await browser.LoginAsync("alice", "definitely wrong " + attempt);
        }

        var (stillLocked, _) = await browser.LoginAsync("alice", StrongPassword);
        Assert.Equal(HttpStatusCode.TooManyRequests, stillLocked.StatusCode);

        harness.Clock.Advance(NodaTime.Duration.FromMinutes(16));
        await using (var db = harness.Db())
        {
            // Identity's persistent lockout runs on wall-clock time; move it into the past as 16 minutes would.
            await db.Users.Where(u => u.Id == ownerId).ExecuteUpdateAsync(set => set.SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var (ok, session) = await browser.LoginAsync("alice", StrongPassword);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.NotNull(session);
    }

    [Fact]
    public async Task SEC_001_B_a_successful_login_resets_the_failure_count()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, options => options.LoginRequestsPerMinutePerAddress = 1000);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        for (var round = 0; round < 3; round++)
        {
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                var (wrong, _) = await browser.LoginAsync("alice", "definitely wrong");
                Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            }

            var (ok, _) = await browser.LoginAsync("alice", StrongPassword);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
    }

    [Fact]
    public async Task SEC_001_B_login_requests_per_address_are_rate_limited_regardless_of_username()
    {
        await using var harness = await AuthHarness.StartAsync(postgres, options => options.LoginRequestsPerMinutePerAddress = 4);
        using var browser = harness.NewBrowser();

        for (var i = 0; i < 4; i++)
        {
            var (response, _) = await browser.LoginAsync("user-" + i, "wrong password " + i); // a different name each time
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var (limited, _) = await browser.LoginAsync("user-5", "wrong password");
        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "too_many_attempts");
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    // ---- Input handling ----

    [Theory]
    [InlineData("{not json", "invalid_request")]
    [InlineData("", "invalid_request")]
    [InlineData("[]", "invalid_request")]
    [InlineData("{\"username\":\"alice\"}", "invalid_request")]                                 // password missing
    [InlineData("{\"username\":null,\"password\":\"x\"}", "invalid_request")]                   // null for a non-nullable field
    [InlineData("{\"username\":5,\"password\":\"x\"}", "invalid_request")]                      // wrong type
    [InlineData("{\"username\":\"alice\",\"password\":\"x\",\"ownerId\":\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"}", "invalid_request")] // unknown field: the owner is never taken from the body
    public async Task SEC_001_B_malformed_login_bodies_are_400_problem_json(string body, string code)
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        using var browser = harness.NewBrowser();
        var token = await browser.GetCsrfAsync();

        using var response = await browser.PostRawAsync("/api/v1/auth/login", body, token);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", text, StringComparison.Ordinal); // no stack trace
    }

    [Fact]
    public async Task SEC_001_B_out_of_range_lengths_are_422_with_field_errors()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        using var browser = harness.NewBrowser();
        var token = await browser.GetCsrfAsync();

        using var empty = await browser.PostAsync("/api/v1/auth/login", new { username = "", password = "" }, token);
        await AssertProblemAsync(empty, HttpStatusCode.UnprocessableEntity, "validation_failed");
        using (var problem = JsonDocument.Parse(await empty.Content.ReadAsStringAsync()))
        {
            var errors = problem.RootElement.GetProperty("errors");
            Assert.True(errors.TryGetProperty("username", out _));
            Assert.True(errors.TryGetProperty("password", out _));
        }

        using var longPassword = await browser.PostAsync("/api/v1/auth/login", new { username = "alice", password = new string('a', 1025) }, token);
        await AssertProblemAsync(longPassword, HttpStatusCode.UnprocessableEntity, "validation_failed");
    }

    // ---- Log hygiene ----

    [Fact]
    public async Task SEC_001_B_submitted_usernames_and_passwords_never_reach_the_logs()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();

        // People type passwords into the username box; both fields are treated as secret.
        const string secretAsUsername = "Tr0ub4dor&3-pasted-into-username";
        const string wrongPassword = "wrong-but-private-passphrase-1";
        await browser.LoginAsync(secretAsUsername, wrongPassword);
        await browser.LoginAsync("alice", wrongPassword);
        await browser.LoginAsync("alice", StrongPassword);
        await browser.PostRawAsync("/api/v1/auth/login", "{\"username\":\"" + secretAsUsername + "\",\"password\":", await browser.GetCsrfAsync()); // malformed body

        var logs = string.Join('\n', harness.Host.Logs.Lines);
        Assert.NotEmpty(harness.Host.Logs.Lines); // the audit trail exists
        Assert.DoesNotContain(secretAsUsername, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(wrongPassword, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(StrongPassword, logs, StringComparison.Ordinal);
        Assert.Contains("login_failed", logs, StringComparison.Ordinal);
        Assert.Contains("login_succeeded", logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SEC_001_B_a_server_fault_is_a_sanitized_500_and_no_secret_reaches_the_logs()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        var token = await browser.GetCsrfAsync();

        // Take the database away: the driver's exception message names the database.
        var database = new Npgsql.NpgsqlConnectionStringBuilder(harness.Connection).Database!;
        await using (var admin = new Npgsql.NpgsqlConnection(postgres.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var drop = admin.CreateCommand();
            drop.CommandText = $"DROP DATABASE \"{database}\" WITH (FORCE)";
            await drop.ExecuteNonQueryAsync();
        }

        const string password = "private-passphrase-never-logged";
        using var response = await browser.PostAsync("/api/v1/auth/login", new { username = "alice", password }, token);

        await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "internal_error");
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(database, body, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", body, StringComparison.Ordinal);
        var logs = string.Join('\n', harness.Host.Logs.Lines);
        Assert.Contains("Unhandled", logs, StringComparison.Ordinal); // the fault is recorded (type and stack)...
        Assert.DoesNotContain("An unhandled exception has occurred", logs, StringComparison.Ordinal); // ...not by the framework, which logs the message
        Assert.DoesNotContain(password, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(new Npgsql.NpgsqlConnectionStringBuilder(harness.Connection).Password!, logs, StringComparison.Ordinal);
    }

    // ---- helpers ----

    private static async Task<long> TimeAsync(AuthHarness.Browser browser, string username, string password)
    {
        var watch = Stopwatch.StartNew();
        var (response, _) = await browser.LoginAsync(username, password);
        watch.Stop();
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        return watch.ElapsedMilliseconds;
    }

    private static async Task<string> NormalizedBodyAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var fields = document.RootElement.EnumerateObject()
            .Where(p => p.Name != "traceId")
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => $"{p.Name}={p.Value}");
        return $"{(int)response.StatusCode}|{string.Join("|", fields)}";
    }

    internal static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var problem = await ReadProblemAsync(response);
        Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
        Assert.Equal((int)status, problem.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.RootElement.GetProperty("traceId").GetString()));
        Assert.StartsWith("https://capturehub.local/problems/", problem.RootElement.GetProperty("type").GetString(), StringComparison.Ordinal);
    }
}
