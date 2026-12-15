using System.Text;
using CaptureHub.Application.Auditing;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Security;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace CaptureHub.Infrastructure.Security;

/// <summary>
/// Writes security events to <c>audit_events</c> and to the log. An event carries an action, the owner ID when known, the
/// kind of actor, an outcome and the request's correlation ID, never a username, password, token or note text.
/// Each event is saved by its own short-lived context so it commits (or fails) independently of whatever unit of work is in
/// flight, and so a rolled-back mutation still leaves its audit trail. A failure to write is logged by exception type only
/// and does not fail the request: the audit trail is evidence, not a gate.
/// </summary>
internal sealed class DbAuditLog(
    DbContextOptions<AppDbContext> options,
    IClock clock,
    ICorrelationContext correlation,
    ILogger<DbAuditLog> logger) : IAuditLog
{
    public async Task RecordAsync(AuditAction action, Guid? ownerId, CancellationToken cancellationToken)
    {
        var name = ToSnakeCase(action);
        var (actorKind, outcome) = Describe(action, ownerId);
        logger.LogInformation("audit {AuditAction} owner={OwnerId} outcome={Outcome}", name, ownerId, outcome);
        try
        {
            await using var audit = new AppDbContext(options);
            audit.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(),
                OwnerId = ownerId,
                ActorKind = actorKind,
                ActorId = ownerId is not null && actorKind == "owner" ? ownerId : null,
                Action = name,
                Outcome = outcome,
                CorrelationId = correlation.Id,
                CreatedAt = clock.GetCurrentInstant(),
            });
            await audit.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Audit event {AuditAction} could not be stored ({ExceptionType})", name, exception.GetType().FullName);
        }
    }

    private static (string ActorKind, string Outcome) Describe(AuditAction action, Guid? ownerId) => action switch
    {
        AuditAction.OwnerCreated or AuditAction.PasswordResetByOperator => ("operator", "success"),
        AuditAction.LoginFailed or AuditAction.PasswordChangeFailed => (ownerId is null ? "anonymous" : "owner", "failure"),
        AuditAction.NotePurgedByRetention => ("system", "success"),
        AuditAction.LoginThrottled => (ownerId is null ? "anonymous" : "owner", "throttled"),
        _ => (ownerId is null ? "anonymous" : "owner", "success"),
    };

    private static string ToSnakeCase(AuditAction action)
    {
        var text = action.ToString();
        var builder = new StringBuilder(text.Length + 4);
        for (var i = 0; i < text.Length; i++)
        {
            if (i > 0 && char.IsUpper(text[i]))
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(text[i]));
        }

        return builder.ToString();
    }
}
