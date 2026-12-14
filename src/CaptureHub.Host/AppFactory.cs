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
        MapShareTargetFallback(app);
        MapSpaFallback(app);
        return app;
    }

    /// <summary>
    /// The installed app's service worker answers POST /share-target itself and never lets it reach the server.
    /// If a request arrives anyway (worker not installed or bypassed), say so in a controlled static page.
    /// It reads no body, saves nothing and echoes nothing (spec 07, spec 08).
    /// </summary>
    private static void MapShareTargetFallback(WebApplication app) =>
        app.MapPost("/share-target", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Content(
                "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>Nothing was saved</title></head>" +
                "<body><main><h1>Nothing was saved</h1><p role=\"alert\">Capture Hub could not receive what you shared because the installed app is not ready. Open Capture Hub once, then share again, or paste or upload it there instead.</p><p><a href=\"/capture\">Open Capture Hub</a></p></main></body></html>",
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status409Conflict);
        });

    /// <summary>
    /// Serves the SPA shell for client routes. Reserved server prefixes never fall back to HTML: an unknown
    /// API path is a JSON 404, not an HTML page.
    /// </summary>
    private static void MapSpaFallback(WebApplication app)
    {
        app.MapFallback(async context =>
        {
            var path = context.Request.Path;
            var reserved = ServerRoutes.IsServerRoute(path);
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
