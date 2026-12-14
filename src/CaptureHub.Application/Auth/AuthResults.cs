namespace CaptureHub.Application.Auth;

/// <summary>An authenticated owner session as the HTTP layer needs it.</summary>
public sealed record OwnerSessionInfo(Guid SessionId, Guid OwnerId, string Username);

public enum LoginStatus
{
    Succeeded,
    InvalidCredentials,
    Throttled,
}

public sealed record LoginResult(LoginStatus Status, OwnerSessionInfo? Session = null, TimeSpan? RetryAfter = null)
{
    public static LoginResult Success(OwnerSessionInfo session) => new(LoginStatus.Succeeded, session);

    public static LoginResult Invalid() => new(LoginStatus.InvalidCredentials);

    public static LoginResult Throttle(TimeSpan retryAfter) => new(LoginStatus.Throttled, RetryAfter: retryAfter);
}

public enum PasswordChangeStatus
{
    Changed,
    InvalidCurrentPassword,
    PolicyViolation,
    Throttled,
}

public sealed record PasswordChangeResult(
    PasswordChangeStatus Status,
    IReadOnlyList<PasswordViolation>? Violations = null,
    TimeSpan? RetryAfter = null);

public enum ProvisioningStatus
{
    Created,
    PasswordReset,
    UsernameTaken,
    InvalidUsername,
    UnknownOwner,
    PolicyViolation,
}

public sealed record ProvisioningResult(
    ProvisioningStatus Status,
    Guid? OwnerId = null,
    IReadOnlyList<PasswordViolation>? Violations = null);
