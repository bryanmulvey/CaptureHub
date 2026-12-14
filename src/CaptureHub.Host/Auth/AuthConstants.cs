namespace CaptureHub.Host.Auth;

public static class AuthConstants
{
    /// <summary>The __Host- prefix makes browsers require Secure, Path=/ and no Domain (contract cookieAuth).</summary>
    public const string SessionCookieName = "__Host-capturehub";

    public const string CsrfCookieName = "__Host-capturehub-csrf";

    /// <summary>Over plain http (localhost development only) the browser rejects a __Host- cookie that lacks Secure, so the prefix is dropped.</summary>
    public const string CsrfCookieNameInsecureOrigin = "capturehub-csrf";

    public const string CsrfHeaderName = "X-CSRF-Token";

    public const string CookieScheme = "capturehub.session";

    /// <summary>Claim carrying the server-side session ID.</summary>
    public const string SessionIdClaim = "ch:sid";

    public const string LoginRateLimitPolicy = "login";
}
