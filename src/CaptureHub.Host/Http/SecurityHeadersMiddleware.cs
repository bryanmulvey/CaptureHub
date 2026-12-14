using CaptureHub.Host.Configuration;

namespace CaptureHub.Host.Http;

/// <summary>
/// Response hardening from spec 03/08: nosniff, CSP (no inline script, no framing, no plugins),
/// no-store for every non-asset response, HTML never cached, hashed assets immutable.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, AppSettings settings)
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; " +
        "connect-src 'self'; worker-src 'self'; manifest-src 'self'; form-action 'self'; " +
        "frame-ancestors 'none'; object-src 'none'; base-uri 'none'";

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(static state =>
        {
            var (ctx, prod) = ((HttpContext, bool))state;
            var headers = ctx.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Frame-Options"] = "DENY";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            headers["Content-Security-Policy"] = ContentSecurityPolicy;
            if (prod && ctx.Request.IsHttps)
            {
                headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
            }

            if (!headers.ContainsKey("Cache-Control"))
            {
                var path = ctx.Request.Path;
                headers["Cache-Control"] = path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable"
                    : IsHtml(ctx) ? "no-cache"
                    : "no-store";
            }

            return Task.CompletedTask;
        }, (context, settings.IsProduction));

        return next(context);
    }

    private static bool IsHtml(HttpContext context) =>
        context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true;
}
