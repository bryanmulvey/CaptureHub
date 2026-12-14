namespace CaptureHub.Application.Auth;

/// <summary>Operator-only owner administration (CLI). There is no public sign-up.</summary>
public interface IOwnerProvisioning
{
    Task<ProvisioningResult> CreateOwnerAsync(string username, string password, CancellationToken cancellationToken);

    /// <summary>Sets a new password, clears lockout and revokes every session of that owner.</summary>
    Task<ProvisioningResult> ResetPasswordAsync(string username, string password, CancellationToken cancellationToken);
}
