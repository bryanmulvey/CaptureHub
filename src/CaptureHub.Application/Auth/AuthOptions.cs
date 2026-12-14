namespace CaptureHub.Application.Auth;

/// <summary>Session and brute-force limits (spec 08). Defaults are the specified values; tests may tighten them.</summary>
public sealed class AuthOptions
{
    /// <summary>A session unused for this long ends (sliding).</summary>
    public TimeSpan SessionIdleTimeout { get; set; } = TimeSpan.FromHours(12);

    /// <summary>A session never lives longer than this, however active.</summary>
    public TimeSpan SessionAbsoluteTimeout { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The idle deadline is only rewritten when the last touch is older than this, so reads are not writes.</summary>
    public TimeSpan SessionTouchInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Failed attempts allowed per window before the account is locked.</summary>
    public int MaxFailedAttempts { get; set; } = 5;

    /// <summary>Login requests accepted per client address per minute, whatever the username (spec 08 rate limits).</summary>
    public int LoginRequestsPerMinutePerAddress { get; set; } = 10;

    /// <summary>Failure counting window and lockout length.</summary>
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);
}
