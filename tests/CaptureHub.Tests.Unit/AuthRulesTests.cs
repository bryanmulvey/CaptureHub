using CaptureHub.Application.Auth;
using CaptureHub.Infrastructure.Identity;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;

namespace CaptureHub.Tests.Unit;

/// <summary>SEC-001 building blocks that need no database: password rules, username rules, lockout arithmetic, hash format.</summary>
public sealed class AuthRulesTests
{
    [Theory]
    [InlineData("correct horse battery", true)]
    [InlineData("exactly-14-char", true)]            // 15
    [InlineData("12345678901234", true)]            // exactly 14
    [InlineData("1234567890123", false)]            // 13
    [InlineData("              ", false)]            // 14 spaces: long enough but blank
    [InlineData("", false)]
    public void Password_policy_enforces_length_and_blank(string password, bool acceptable) =>
        Assert.Equal(acceptable, PasswordPolicy.Validate("owner", password).Count == 0);

    [Fact]
    public void Password_policy_counts_characters_not_UTF16_units()
    {
        var emoji = string.Concat(Enumerable.Repeat("😀", 14)); // 14 characters, 28 UTF-16 units
        Assert.Empty(PasswordPolicy.Validate("owner", emoji));
        Assert.Contains(PasswordViolation.TooShort, PasswordPolicy.Validate("owner", string.Concat(Enumerable.Repeat("😀", 13))));
    }

    [Fact]
    public void Password_policy_has_an_upper_bound_and_does_not_enumerate_huge_input()
    {
        Assert.Empty(PasswordPolicy.Validate("owner", new string('a', PasswordPolicy.MaxLength)));
        Assert.Contains(PasswordViolation.TooLong, PasswordPolicy.Validate("owner", new string('a', PasswordPolicy.MaxLength + 1)));
        Assert.Equal([PasswordViolation.TooLong], PasswordPolicy.Validate("owner", new string('a', 5_000_000)));
    }

    [Fact]
    public void Password_policy_rejects_username_inside_password_and_unchanged_password()
    {
        Assert.Contains(PasswordViolation.ContainsUsername, PasswordPolicy.Validate("Alice", "my-ALICE-secret-phrase"));
        Assert.Contains(PasswordViolation.SameAsCurrent, PasswordPolicy.Validate("alice", "a long unchanged passphrase", "a long unchanged passphrase"));
        Assert.DoesNotContain(PasswordViolation.SameAsCurrent, PasswordPolicy.Validate("alice", "a long unchanged passphrase!", "a long unchanged passphrase"));
    }

    [Theory]
    [InlineData("owner", true)]
    [InlineData("a.b-c_d@e+f", true)]
    [InlineData("ab", false)]
    [InlineData("has space", false)]
    [InlineData("tab\tchar", false)]
    [InlineData("ünïcode", false)]
    [InlineData("<script>", false)]
    public void Usernames_for_creation_are_short_ascii_and_unambiguous(string username, bool valid) =>
        Assert.Equal(valid, UsernameRules.IsValidForCreation(username));

    [Fact]
    public void Usernames_are_limited_to_64_characters_at_creation()
    {
        Assert.True(UsernameRules.IsValidForCreation(new string('a', 64)));
        Assert.False(UsernameRules.IsValidForCreation(new string('a', 65)));
    }

    [Fact]
    public void New_password_hashes_are_Identity_V3_PBKDF2_SHA512_with_600000_iterations()
    {
        var hasher = new PasswordHasher<OwnerUser>(Options.Create(new PasswordHasherOptions
        {
            CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
            IterationCount = IdentityRegistration.PasswordHashIterations,
        }));

        var bytes = Convert.FromBase64String(hasher.HashPassword(new OwnerUser(), "a sufficiently long passphrase"));
        Assert.Equal(0x01, bytes[0]);                                         // format marker V3
        Assert.Equal(2u, ReadBigEndian(bytes, 1));                            // KeyDerivationPrf.HMACSHA512
        Assert.Equal(600_000u, ReadBigEndian(bytes, 5));                      // iterations
        Assert.Equal(16u, ReadBigEndian(bytes, 9));                           // 128-bit salt
        Assert.Equal(1 + 12 + 16 + 32, bytes.Length);                         // 256-bit subkey
    }

    private static uint ReadBigEndian(byte[] bytes, int offset) =>
        (uint)((bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3]);

    private static (LoginThrottle Throttle, FakeClock Clock) NewThrottle(int max = 5)
    {
        var clock = new FakeClock(Instant.FromUtc(2026, 12, 14, 12, 0));
        return (new LoginThrottle(clock, max, Duration.FromMinutes(15)), clock);
    }

    [Fact]
    public void Throttle_allows_five_attempts_then_locks_for_fifteen_minutes()
    {
        var (throttle, clock) = NewThrottle();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(throttle.TryBegin("u:ALICE", out _), $"attempt {i + 1}");
        }

        Assert.False(throttle.TryBegin("u:ALICE", out var wait));
        Assert.InRange(wait, TimeSpan.FromMinutes(14.9), TimeSpan.FromMinutes(15));

        clock.Advance(Duration.FromMinutes(14));
        Assert.False(throttle.TryBegin("u:ALICE", out _));

        clock.Advance(Duration.FromSeconds(66));
        Assert.True(throttle.TryBegin("u:ALICE", out _));
    }

    [Fact]
    public void Throttle_treats_every_key_alike_and_keeps_keys_separate()
    {
        var (throttle, _) = NewThrottle();
        for (var i = 0; i < 5; i++)
        {
            throttle.TryBegin("u:NOSUCHUSER", out _);
        }

        Assert.False(throttle.TryBegin("u:NOSUCHUSER", out _)); // unknown names lock exactly like real ones
        Assert.True(throttle.TryBegin("u:OTHER", out _));
    }

    [Fact]
    public void Throttle_success_clears_the_counter()
    {
        var (throttle, _) = NewThrottle();
        for (var i = 0; i < 4; i++)
        {
            throttle.TryBegin("u:ALICE", out _);
        }

        throttle.Succeeded("u:ALICE");
        for (var i = 0; i < 5; i++)
        {
            Assert.True(throttle.TryBegin("u:ALICE", out _));
        }
    }

    [Fact]
    public void Throttle_failures_outside_the_window_do_not_accumulate()
    {
        var (throttle, clock) = NewThrottle();
        for (var i = 0; i < 4; i++)
        {
            throttle.TryBegin("u:ALICE", out _);
        }

        clock.Advance(Duration.FromMinutes(16));
        for (var i = 0; i < 5; i++)
        {
            Assert.True(throttle.TryBegin("u:ALICE", out _), $"attempt {i + 1} after the window");
        }

        Assert.False(throttle.TryBegin("u:ALICE", out _));
    }

    [Fact]
    public void Throttle_concurrent_guesses_cannot_exceed_the_limit()
    {
        var (throttle, _) = NewThrottle();
        var allowed = 0;
        Parallel.For(0, 500, _i =>
        {
            if (throttle.TryBegin("u:ALICE", out _))
            {
                Interlocked.Increment(ref allowed);
            }
        });

        Assert.Equal(5, allowed);
    }

    [Fact]
    public void Throttle_memory_is_bounded_under_a_flood_of_distinct_usernames()
    {
        var (throttle, _) = NewThrottle();
        for (var i = 0; i < 25_000; i++)
        {
            throttle.TryBegin("u:FLOOD" + i, out _);
        }

        Assert.True(throttle.Count <= 10_000, $"entries: {throttle.Count}");
    }
}
