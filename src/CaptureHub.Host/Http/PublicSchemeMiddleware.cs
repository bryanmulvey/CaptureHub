using CaptureHub.Host.Configuration;

namespace CaptureHub.Host.Http;

/// <summary>
/// The app is only reachable through its configured public origin (HostGuard enforces the host). When that origin is
/// https but the request arrives as plain http, it came through a TLS-terminating proxy whose forwarded headers are
/// not (yet) trusted: treat it as https so Secure cookies and the anti-CSRF cookie work instead of failing with a 500.
/// For an http origin (localhost development only, enforced by AppSettings) nothing changes.
/// </summary>
public sealed class PublicSchemeMiddleware(RequestDelegate next, AppSettings settings)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (settings.PublicOrigin.Scheme == Uri.UriSchemeHttps && !context.Request.IsHttps)
        {
            context.Request.Scheme = Uri.UriSchemeHttps;
        }

        return next(context);
    }
}
