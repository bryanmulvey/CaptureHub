using CaptureHub.Tests.Integration.Support;
using Microsoft.EntityFrameworkCore;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Auth;

/// <summary>Operator provisioning (spec 08/09): no public sign-up, secrets only through stdin, nothing secret echoed or stored in clear.</summary>
[Collection(PostgresCollection.Name)]
public sealed class OwnerCliTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Owner_create_stores_a_V3_PBKDF2_hash_and_never_echoes_the_password()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);

        var (exit, output, error) = await harness.RunOwnerCliAsync("create", "alice", StrongPassword);

        Assert.Equal(0, exit);
        Assert.Contains("alice", output, StringComparison.Ordinal);
        Assert.DoesNotContain(StrongPassword, output + error, StringComparison.Ordinal);
        await using var db = harness.Db();
        var user = await db.Users.AsNoTracking().SingleAsync();
        Assert.Equal("alice", user.UserName);
        Assert.DoesNotContain(StrongPassword, user.PasswordHash, StringComparison.Ordinal);
        var bytes = Convert.FromBase64String(user.PasswordHash!);
        Assert.Equal(0x01, bytes[0]);                                                    // Identity V3
        Assert.Equal(600_000, (bytes[5] << 24) | (bytes[6] << 16) | (bytes[7] << 8) | bytes[8]);
    }

    [Fact]
    public async Task Owner_create_can_make_additional_isolated_owners_but_refuses_duplicates_case_insensitively()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        var alice = await harness.CreateOwnerAsync("alice");
        var bob = await harness.CreateOwnerAsync("bob");
        Assert.NotEqual(alice, bob);

        var (exit, _, error) = await harness.RunOwnerCliAsync("create", "ALICE", StrongPassword);

        Assert.Equal(1, exit);
        Assert.Contains("already in use", error, StringComparison.Ordinal);
        await using var db = harness.Db();
        Assert.Equal(2, await db.Users.CountAsync());
    }

    [Theory]
    [InlineData("alice", "too short", 3, "at least 14")]
    [InlineData("alice", "alice-in-the-password", 3, "cannot contain the username")]
    [InlineData("a b", "a perfectly good passphrase", 3, "Invalid username")]
    [InlineData("al", "a perfectly good passphrase", 3, "Invalid username")]
    public async Task Owner_create_rejects_weak_passwords_and_bad_usernames_without_echoing_the_password(string username, string password, int expectedExit, string expectedMessage)
    {
        await using var harness = await AuthHarness.StartAsync(postgres);

        var (exit, output, error) = await harness.RunOwnerCliAsync("create", username, password);

        Assert.Equal(expectedExit, exit);
        Assert.Contains(expectedMessage, error, StringComparison.Ordinal);
        Assert.DoesNotContain(password, output + error, StringComparison.Ordinal);
        await using var db = harness.Db();
        Assert.Empty(await db.Users.ToListAsync());
    }

    [Fact]
    public async Task Owner_commands_without_a_password_on_stdin_or_with_unknown_verbs_fail_with_usage()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);

        var (noPassword, _, noPasswordError) = await harness.RunOwnerCliAsync("create", "alice", string.Empty);
        var (badVerb, _, badVerbError) = await harness.RunOwnerCliAsync("delete-everything", "alice", StrongPassword);

        Assert.Equal(2, noPassword);
        Assert.Contains("No password", noPasswordError, StringComparison.Ordinal);
        Assert.Equal(2, badVerb);
        Assert.Contains("Usage", badVerbError, StringComparison.Ordinal);
        await using var db = harness.Db();
        Assert.Empty(await db.Users.ToListAsync());
    }

    [Fact]
    public async Task Reset_password_for_an_unknown_owner_fails_cleanly()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);

        var (exit, _, error) = await harness.RunOwnerCliAsync("reset-password", "nobody", StrongPassword);

        Assert.Equal(1, exit);
        Assert.Contains("No owner has that username", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_an_owner_row_removes_their_sessions_through_the_foreign_key()
    {
        await using var harness = await AuthHarness.StartAsync(postgres);
        var ownerId = await harness.CreateOwnerAsync("alice");
        using var browser = harness.NewBrowser();
        await browser.LoginAsync("alice", StrongPassword);

        await using var db = harness.Db();
        Assert.Equal(1, await db.OwnerSessions.CountAsync());

        // Owned rows restrict deletion of their owner, so the audit trail and preferences must be dealt with explicitly first
        // (owner deletion is an explicit admin procedure, never a blind cascade).
        var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Users.Where(u => u.Id == ownerId).ExecuteDeleteAsync());
        Assert.Equal("23503", refused.SqlState);

        await db.AuditEvents.IgnoreQueryFilters().Where(e => e.OwnerId == ownerId).ExecuteDeleteAsync();
        await db.Preferences.IgnoreQueryFilters().Where(p => p.OwnerId == ownerId).ExecuteDeleteAsync();
        await db.Users.Where(u => u.Id == ownerId).ExecuteDeleteAsync();

        Assert.Equal(0, await db.OwnerSessions.CountAsync());
    }
}
