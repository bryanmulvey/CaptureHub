using CaptureHub.Host.Configuration;
using CaptureHub.Host.Health;
using CaptureHub.Host.Http;
using CaptureHub.Infrastructure;
using CaptureHub.Infrastructure.Storage;
using Microsoft.AspNetCore.HttpOverrides;
using NodaTime;

namespace CaptureHub.Host;

public static class AppFactory
{
    private static readonly string[] ReservedPrefixes = ["/api", "/mcp", "/connect", "/.well-known", "/health"];

    public static WebApplication Build(string[] args)
    {
        RuntimeSelfCheck.EnsureOrThrow();
        var builder = WebApplication.CreateBuilder(args);
        var settings = AppSettings.Load(builder.Configuration, builder.Environment.IsProduction());

        var dataRoot = new DataRoot(settings.DataRoot);
        dataRoot.EnsureWritable(); // fail startup if the data volume is inaccessible (spec 09)

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<IClock>(SystemClock.Instance);
        builder.Services.AddInfrastructure(settings.ResolveConnectionString(), dataRoot);

        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);
        builder.Logging.SetMinimumLevel(settings.LogLevel);
        // The framework's request logs include query strings (search text). We log our own, query-free, lines.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            // Default cap for JSON endpoints. Upload and import endpoints raise it per endpoint (T07, T17).
            kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
        });

        if (settings.TrustedProxy is { } proxy)
        {
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();
                options.KnownIPNetworks.Add(proxy);
            });
        }

        var app = builder.Build();

        if (settings.TrustedProxy is not null)
        {
            app.UseForwardedHeaders();
        }

        app.UseMiddleware<RequestIdMiddleware>();
        app.UseExceptionHandler(errors => errors.Run(async context =>
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Unhandled");
            var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
            // Type and stack only: exception messages can carry user content or connection details.
            logger.LogError("Unhandled {ExceptionType} {StackTrace}", feature?.Error.GetType().FullName, feature?.Error.StackTrace);
            await Problems.Create(context, StatusCodes.Status500InternalServerError, "internal_error", "Unexpected error").ExecuteAsync(context);
        }));
        app.UseMiddleware<HostGuardMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<RequestLoggingMiddleware>();

        app.UseStaticFiles();
        app.MapHealthEndpoints();
        MapSpaFallback(app);
        return app;
    }

    /// <summary>
    /// Serves the SPA shell for client routes. Reserved server prefixes never fall back to HTML: an unknown
    /// API path is a JSON 404, not an HTML page.
    /// </summary>
    private static void MapSpaFallback(WebApplication app)
    {
        app.MapFallback(async context =>
        {
            var path = context.Request.Path;
            var reserved = ReservedPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
            var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
            if (reserved || !index.Exists || !HttpMethods.IsGet(context.Request.Method))
            {
                await Problems.Create(context, StatusCodes.Status404NotFound, "not_found", "Not found").ExecuteAsync(context);
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(index);
        });
    }
}
