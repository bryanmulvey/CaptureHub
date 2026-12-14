using CaptureHub.Application.Auditing;
using Microsoft.Extensions.Logging;

namespace CaptureHub.Infrastructure.Identity;

/// <summary>Writes audit events as structured log lines (action + owner ID only). T03 adds the durable table.</summary>
internal sealed class LoggerAuditLog(ILogger<LoggerAuditLog> logger) : IAuditLog
{
    public Task RecordAsync(AuditAction action, Guid? ownerId, CancellationToken cancellationToken)
    {
        logger.LogInformation("audit {AuditAction} owner={OwnerId}", action, ownerId);
        return Task.CompletedTask;
    }
}
