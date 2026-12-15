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

    /// <summary>The owner permanently deleted a note from the trash (destructive operations are audited, spec 08).</summary>
    NotePurged,

    /// <summary>The retention job removed a note that had been in the trash for 30 days.</summary>
    NotePurgedByRetention,

    /// <summary>The owner deleted a tag; its assignments were removed and its child tags moved up.</summary>
    TagDeleted,
}

/// <summary>
/// Security-relevant events (spec 08). Entries carry an action and an owner ID only: never a submitted username,
/// password, note text or token. T03 backs this with the audit_events table.
/// </summary>
public interface IAuditLog
{
    Task RecordAsync(AuditAction action, Guid? ownerId, CancellationToken cancellationToken);
}
