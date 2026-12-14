namespace CaptureHub.Application.Security;

/// <summary>What a presented personal access token is allowed to do. Null from the validator means "not a valid token".</summary>
public sealed record ApiTokenIdentity(Guid TokenId, Guid OwnerId, IReadOnlySet<string> Scopes);

/// <summary>
/// Validates a presented REST token: well-formed, known, not expired, not revoked, and compared against the stored hash in
/// constant time. Minting and revoking arrive in T14; this interface is what authentication depends on.
/// </summary>
public interface IApiTokenValidator
{
    Task<ApiTokenIdentity?> ValidateAsync(string presentedToken, CancellationToken cancellationToken);
}
