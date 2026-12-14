namespace CaptureHub.Application.Api;

public enum CredentialKind
{
    /// <summary>Browser session cookie: the signed-in owner, with every owner scope (CSRF still applies).</summary>
    Cookie,

    /// <summary>REST personal access token: only the scopes it was issued with.</summary>
    PersonalAccessToken,
}

public enum AccessDecision
{
    Allowed,

    /// <summary>This kind of credential may not call the operation at all (a PAT on a cookie-only operation).</summary>
    CredentialNotAllowed,

    /// <summary>The credential is acceptable but lacks a required scope.</summary>
    InsufficientScope,
}

/// <summary>
/// The pure rule that decides whether a credential may call a contract operation. It runs before any use case or object
/// lookup, so a token without the scope learns nothing about whether the target exists (SEC-002-B).
/// </summary>
public static class OperationAccess
{
    public static AccessDecision Evaluate(OperationInfo operation, CredentialKind credential, IReadOnlySet<string> scopes)
    {
        if (credential == CredentialKind.Cookie)
        {
            return operation.AllowsCookie ? AccessDecision.Allowed : AccessDecision.CredentialNotAllowed;
        }

        if (!operation.AllowsPat)
        {
            return AccessDecision.CredentialNotAllowed;
        }

        if (operation.RequiredScopes.Count == 0)
        {
            return AccessDecision.Allowed;
        }

        var satisfied = operation.ScopesAnyOf
            ? operation.RequiredScopes.Any(scopes.Contains)
            : operation.RequiredScopes.All(scopes.Contains);
        return satisfied ? AccessDecision.Allowed : AccessDecision.InsufficientScope;
    }
}
