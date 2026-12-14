using CaptureHub.Application.Auditing;
using CaptureHub.Application.Auth;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;

namespace CaptureHub.Infrastructure.Identity;

internal sealed class AuthService(
    AppDbContext db,
    UserManager<OwnerUser> users,
    LoginThrottle throttle,
    DummyPasswordHash dummyHash,
    IAuditLog audit,
    IClock clock,
    IOptions<AuthOptions> options) : IAuthService
{
    private static readonly Duration SessionRetention = Duration.FromDays(1);

    private AuthOptions Options => options.Value;

    public async Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken)
    {
        // Bound everything before it is used as a key or hashed.
        var name = (username.Length > UsernameRules.LoginMaxLength ? username[..UsernameRules.LoginMaxLength] : username).Trim();
        if (password.Length > PasswordPolicy.MaxLength * 2)
        {
            dummyHash.Verify("x");
            return LoginResult.Invalid();
        }

        var key = "u:" + UsernameRules.Normalize(name);
        if (!throttle.TryBegin(key, out var retryAfter))
        {
            await audit.RecordAsync(AuditAction.LoginThrottled, null, cancellationToken);
            return LoginResult.Throttle(retryAfter);
        }

        var user = await users.FindByNameAsync(name);
        if (user is null)
        {
            dummyHash.Verify(password);
            await audit.RecordAsync(AuditAction.LoginFailed, null, cancellationToken);
            return LoginResult.Invalid();
        }

        if (await users.IsLockedOutAsync(user))
        {
            await audit.RecordAsync(AuditAction.LoginThrottled, user.Id, cancellationToken);
            return LoginResult.Throttle(RemainingLockout(user));
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);
            await audit.RecordAsync(AuditAction.LoginFailed, user.Id, cancellationToken);
            return LoginResult.Invalid();
        }

        await users.ResetAccessFailedCountAsync(user);
        throttle.Succeeded(key);

        var session = await StartSessionAsync(user, cancellationToken);
        await audit.RecordAsync(AuditAction.LoginSucceeded, user.Id, cancellationToken);
        return LoginResult.Success(session);
    }

    public async Task<OwnerSessionInfo?> ValidateSessionAsync(Guid sessionId, Guid ownerId, CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant();
        var row = await db.OwnerSessions
            .AsNoTracking()
            .Where(s => s.Id == sessionId && s.OwnerId == ownerId && s.RevokedAt == null
                && s.IdleExpiresAt > now && s.AbsoluteExpiresAt > now)
            .Join(db.Users, s => s.OwnerId, u => u.Id, (s, u) => new { s.LastSeenAt, s.AbsoluteExpiresAt, u.UserName })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null || row.UserName is null)
        {
            return null;
        }

        if (now - row.LastSeenAt >= Duration.FromTimeSpan(Options.SessionTouchInterval))
        {
            var idle = Instant.Min(now + Duration.FromTimeSpan(Options.SessionIdleTimeout), row.AbsoluteExpiresAt);
            await db.OwnerSessions
                .Where(s => s.Id == sessionId && s.RevokedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now).SetProperty(s => s.IdleExpiresAt, idle), cancellationToken);
        }

        return new OwnerSessionInfo(sessionId, ownerId, row.UserName);
    }

    public async Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant();
        var ownerId = await db.OwnerSessions.Where(s => s.Id == sessionId).Select(s => (Guid?)s.OwnerId).FirstOrDefaultAsync(cancellationToken);
        await db.OwnerSessions
            .Where(s => s.Id == sessionId && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, (Instant?)now), cancellationToken);
        await audit.RecordAsync(AuditAction.Logout, ownerId, cancellationToken);
    }

    public async Task<PasswordChangeResult> ChangePasswordAsync(Guid ownerId, string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(ownerId.ToString());
        if (user is null || currentPassword.Length > PasswordPolicy.MaxLength * 2)
        {
            return new PasswordChangeResult(PasswordChangeStatus.InvalidCurrentPassword);
        }

        var violations = PasswordPolicy.Validate(user.UserName ?? string.Empty, newPassword, currentPassword);
        if (violations.Count > 0)
        {
            return new PasswordChangeResult(PasswordChangeStatus.PolicyViolation, violations);
        }

        var key = "p:" + ownerId;
        if (!throttle.TryBegin(key, out var retryAfter))
        {
            await audit.RecordAsync(AuditAction.PasswordChangeFailed, ownerId, cancellationToken);
            return new PasswordChangeResult(PasswordChangeStatus.Throttled, RetryAfter: retryAfter);
        }

        if (await users.IsLockedOutAsync(user))
        {
            return new PasswordChangeResult(PasswordChangeStatus.Throttled, RetryAfter: RemainingLockout(user));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch)))
            {
                await users.AccessFailedAsync(user);
                await audit.RecordAsync(AuditAction.PasswordChangeFailed, ownerId, cancellationToken);
                return new PasswordChangeResult(PasswordChangeStatus.InvalidCurrentPassword);
            }

            return new PasswordChangeResult(PasswordChangeStatus.PolicyViolation, []);
        }

        await RevokeAllSessionsAsync(ownerId, cancellationToken);
        await users.ResetAccessFailedCountAsync(user);
        await transaction.CommitAsync(cancellationToken);

        throttle.Succeeded(key);
        await audit.RecordAsync(AuditAction.PasswordChanged, ownerId, cancellationToken);
        return new PasswordChangeResult(PasswordChangeStatus.Changed);
    }

    internal Task RevokeAllSessionsAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant();
        return db.OwnerSessions
            .Where(s => s.OwnerId == ownerId && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, (Instant?)now), cancellationToken);
    }

    private async Task<OwnerSessionInfo> StartSessionAsync(OwnerUser user, CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant();
        var absolute = now + Duration.FromTimeSpan(Options.SessionAbsoluteTimeout);
        var session = new OwnerSession
        {
            Id = Guid.NewGuid(),
            OwnerId = user.Id,
            CreatedAt = now,
            LastSeenAt = now,
            AbsoluteExpiresAt = absolute,
            IdleExpiresAt = Instant.Min(now + Duration.FromTimeSpan(Options.SessionIdleTimeout), absolute),
        };
        db.OwnerSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);

        // Keep the table bounded: forget this owner's sessions that ended more than a day ago.
        var cutoff = now - SessionRetention;
        await db.OwnerSessions
            .Where(s => s.OwnerId == user.Id && (s.AbsoluteExpiresAt < cutoff || s.IdleExpiresAt < cutoff || s.RevokedAt < cutoff))
            .ExecuteDeleteAsync(cancellationToken);

        return new OwnerSessionInfo(session.Id, user.Id, user.UserName!);
    }

    private TimeSpan RemainingLockout(OwnerUser user)
    {
        var remaining = (user.LockoutEnd ?? DateTimeOffset.UtcNow) - DateTimeOffset.UtcNow;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1);
    }
}
