namespace CaptureHub.Host.Http;

/// <summary>Path prefixes owned by the server. They never fall back to the SPA shell and are never cacheable.</summary>
public static class ServerRoutes
{
    public static readonly string[] Prefixes = ["/api", "/mcp", "/connect", "/.well-known", "/health", "/auth"];

    public static bool IsServerRoute(PathString path) =>
        Prefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
}
