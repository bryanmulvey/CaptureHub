namespace CaptureHub.Application.Auth;

/// <summary>Interactive owner authentication. Owner IDs come from the authenticated session, never from input.</summary>
public interface IAuthService
{
    /// <summary>Checks credentials and, on success, starts a new server-side session.</summary>
    Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the session if it still exists, is not revoked and is within both deadlines, and slides the idle
    /// deadline. Null means the cookie must be treated as unauthenticated.
    /// </summary>
    Task<OwnerSessionInfo?> ValidateSessionAsync(Guid sessionId, Guid ownerId, CancellationToken cancellationToken);

    Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>Changes the owner's password and revokes every session of that owner (including this one).</summary>
    Task<PasswordChangeResult> ChangePasswordAsync(Guid ownerId, string currentPassword, string newPassword, CancellationToken cancellationToken);
}
