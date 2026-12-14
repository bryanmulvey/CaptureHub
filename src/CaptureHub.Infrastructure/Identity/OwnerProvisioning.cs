using CaptureHub.Application.Auditing;
using CaptureHub.Application.Auth;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using CaptureHub.Domain.Preferences;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CaptureHub.Infrastructure.Identity;

internal sealed class OwnerProvisioning(
    AppDbContext db,
    UserManager<OwnerUser> users,
    AuthService auth,
    IAuditLog audit,
    IClock clock) : IOwnerProvisioning
{
    public async Task<ProvisioningResult> CreateOwnerAsync(string username, string password, CancellationToken cancellationToken)
    {
        if (!UsernameRules.IsValidForCreation(username))
        {
            return new ProvisioningResult(ProvisioningStatus.InvalidUsername);
        }

        var violations = PasswordPolicy.Validate(username, password);
        if (violations.Count > 0)
        {
            return new ProvisioningResult(ProvisioningStatus.PolicyViolation, Violations: violations);
        }

        var owner = new OwnerUser { Id = Guid.NewGuid(), UserName = username };
        try
        {
            // The owner and their default preferences row are created together or not at all.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var result = await users.CreateAsync(owner, password);
            if (!result.Succeeded)
            {
                return result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
                    ? new ProvisioningResult(ProvisioningStatus.UsernameTaken)
                    : new ProvisioningResult(ProvisioningStatus.InvalidUsername);
            }

            db.Preferences.Add(new UserPreferences { OwnerId = owner.Id, UpdatedAt = clock.GetCurrentInstant() });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two creators raced past the duplicate check; the unique index decided.
            return new ProvisioningResult(ProvisioningStatus.UsernameTaken);
        }

        await audit.RecordAsync(AuditAction.OwnerCreated, owner.Id, cancellationToken);
        return new ProvisioningResult(ProvisioningStatus.Created, owner.Id);
    }

    public async Task<ProvisioningResult> ResetPasswordAsync(string username, string password, CancellationToken cancellationToken)
    {
        var owner = await users.FindByNameAsync(username.Trim());
        if (owner is null)
        {
            return new ProvisioningResult(ProvisioningStatus.UnknownOwner);
        }

        var violations = PasswordPolicy.Validate(owner.UserName ?? string.Empty, password);
        if (violations.Count > 0)
        {
            return new ProvisioningResult(ProvisioningStatus.PolicyViolation, owner.Id, violations);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var removed = await users.RemovePasswordAsync(owner);
        var added = removed.Succeeded ? await users.AddPasswordAsync(owner, password) : removed;
        if (!added.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new ProvisioningResult(ProvisioningStatus.PolicyViolation, owner.Id, []);
        }

        await users.SetLockoutEndDateAsync(owner, null);
        await users.ResetAccessFailedCountAsync(owner);
        await auth.RevokeAllSessionsAsync(owner.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await audit.RecordAsync(AuditAction.PasswordResetByOperator, owner.Id, cancellationToken);
        return new ProvisioningResult(ProvisioningStatus.PasswordReset, owner.Id);
    }
}
