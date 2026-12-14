namespace CaptureHub.Application.Auditing;

public enum AuditAction
{
    LoginSucceeded,
    LoginFailed,
    LoginThrottled,
    Logout,
    PasswordChanged,
    PasswordChangeFailed,
    OwnerCreated,
    PasswordResetByOperator,
}

/// <summary>
/// Security-relevant events (spec 08). Entries carry an action and an owner ID only: never a submitted username,
/// password, note text or token. T03 backs this with the audit_events table.
/// </summary>
public interface IAuditLog
{
    Task RecordAsync(AuditAction action, Guid? ownerId, CancellationToken cancellationToken);
}
