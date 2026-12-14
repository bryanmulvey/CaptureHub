using CaptureHub.Application.Api;

namespace CaptureHub.Host.Auth;

public static class AuthConstants
{
    /// <summary>The __Host- prefix makes browsers require Secure, Path=/ and no Domain (contract cookieAuth).</summary>
    public const string SessionCookieName = "__Host-capturehub";

    public const string CsrfCookieName = "__Host-capturehub-csrf";

    /// <summary>Over plain http (localhost development only) the browser rejects a __Host- cookie that lacks Secure, so the prefix is dropped.</summary>
    public const string CsrfCookieNameInsecureOrigin = "capturehub-csrf";

    public const string CsrfHeaderName = "X-CSRF-Token";

    /// <summary>The scheme requests are authenticated with; it picks the cookie or the personal access token handler per request.</summary>
    public const string AuthScheme = "capturehub.auth";

    public const string CookieScheme = "capturehub.session";

    public const string PatScheme = "capturehub.pat";

    /// <summary>One claim per scope granted to a personal access token.</summary>
    public const string ScopeClaim = "ch:scope";

    public const string TokenIdClaim = "ch:tid";

    /// <summary>Claim carrying the server-side session ID.</summary>
    public const string SessionIdClaim = "ch:sid";

    public const string LoginRateLimitPolicy = "login";

    /// <summary>Which credential authenticated this request. The authentication type is set by the handler, never by the caller.</summary>
    public static CredentialKind CredentialOf(System.Security.Claims.ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == PatScheme ? CredentialKind.PersonalAccessToken : CredentialKind.Cookie;

    /// <summary>The scopes of a personal access token. A browser session is not limited by scope, so it carries none here.</summary>
    public static IReadOnlySet<string> ScopesOf(System.Security.Claims.ClaimsPrincipal user) =>
        user.FindAll(ScopeClaim).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
}
