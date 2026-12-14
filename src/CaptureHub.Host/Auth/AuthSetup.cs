using System.Security.Claims;
using System.Threading.RateLimiting;
using CaptureHub.Application.Api;
using CaptureHub.Application.Auth;
using CaptureHub.Host.Configuration;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace CaptureHub.Host.Auth;

public static class AuthSetup
{
    public static IServiceCollection AddOwnerWebAuth(this IServiceCollection services, AppSettings settings)
    {
        var httpsOrigin = settings.PublicOrigin.Scheme == Uri.UriSchemeHttps;
        services.AddAuthentication(AuthConstants.AuthScheme)
            .AddPolicyScheme(AuthConstants.AuthScheme, "Session cookie or personal access token", options =>
            {
                // Any Authorization header means a token request: no fallback to a cookie when the token is bad.
                options.ForwardDefaultSelector = context =>
                    context.Request.Headers.ContainsKey(Microsoft.Net.Http.Headers.HeaderNames.Authorization) ? AuthConstants.PatScheme : AuthConstants.CookieScheme;
            })
            .AddScheme<AuthenticationSchemeOptions, PatAuthenticationHandler>(AuthConstants.PatScheme, displayName: null, configureOptions: null)
            .AddCookie(AuthConstants.CookieScheme, (CookieAuthenticationOptions options) =>
            {
                options.Cookie.Name = AuthConstants.SessionCookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always; // localhost is a secure context in browsers
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.Path = "/";
                options.Cookie.IsEssential = true;
                // The server-side session row is authoritative for both deadlines; the cookie only needs to be no longer.
                options.ExpireTimeSpan = TimeSpan.FromDays(7);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context => WriteProblem(context.HttpContext, ProblemCodes.Unauthenticated);
                options.Events.OnRedirectToAccessDenied = context => WriteProblem(context.HttpContext, ProblemCodes.Forbidden);
                options.Events.OnValidatePrincipal = ValidateSessionAsync;
            });

        // Deny by default: an endpoint with no authorization metadata still requires a signed-in owner.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = httpsOrigin ? AuthConstants.CsrfCookieName : AuthConstants.CsrfCookieNameInsecureOrigin;
            options.Cookie.HttpOnly = true;
            // Antiforgery refuses to run on a plain-http request with Always; localhost development is the only http origin.
            options.Cookie.SecurePolicy = httpsOrigin ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            options.HeaderName = AuthConstants.CsrfHeaderName;
            options.SuppressXFrameOptionsHeader = true; // SecurityHeadersMiddleware sets framing policy
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                await Problems.Create(context.HttpContext, ProblemCodes.TooManyAttempts with { Title = "Too many requests" }).ExecuteAsync(context.HttpContext);
            };
            options.AddPolicy(AuthConstants.LoginRateLimitPolicy, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.LoginRequestsPerMinutePerAddress;
                return RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
        });
        return services;
    }

    public static ClaimsPrincipal CreatePrincipal(OwnerSessionInfo session) =>
        new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, session.OwnerId.ToString()),
                new Claim(ClaimTypes.Name, session.Username),
                new Claim(AuthConstants.SessionIdClaim, session.SessionId.ToString()),
            ],
            AuthConstants.CookieScheme));

    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var owner = Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId);
        var session = Guid.TryParse(principal?.FindFirstValue(AuthConstants.SessionIdClaim), out var sessionId);
        if (owner && session)
        {
            var auth = context.HttpContext.RequestServices.GetRequiredService<IAuthService>();
            if (await auth.ValidateSessionAsync(sessionId, ownerId, context.HttpContext.RequestAborted) is not null)
            {
                return;
            }
        }

        // Revoked, expired or malformed: treat as signed out and clear the browser's cookie.
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(AuthConstants.CookieScheme);
    }

    private static Task WriteProblem(HttpContext context, ProblemCode problem) =>
        Problems.Create(context, problem).ExecuteAsync(context);
}
