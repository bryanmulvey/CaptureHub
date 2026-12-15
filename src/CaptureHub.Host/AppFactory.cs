using CaptureHub.Application.Api;
using CaptureHub.Host.Api;
using CaptureHub.Host.Auth;
using CaptureHub.Host.Capture;
using CaptureHub.Host.Configuration;
using CaptureHub.Host.Health;
using CaptureHub.Host.Http;
using CaptureHub.Host.Notes;
using CaptureHub.Host.Tags;
using CaptureHub.Infrastructure;
using CaptureHub.Infrastructure.Storage;
using Microsoft.AspNetCore.HttpOverrides;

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
        builder.Services.AddInfrastructure(settings.ResolveConnectionString(), dataRoot, settings.TrashRetentionDays);
        builder.Services.AddOwnerWebAuth(settings);
        builder.Services.AddSingleton<IEndpointModule, AuthEndpointModule>();
        builder.Services.AddSingleton<IEndpointModule, NoteEndpointModule>();
        builder.Services.AddSingleton<IEndpointModule, TagEndpointModule>();
        builder.Services.AddSingleton<IEndpointModule, CaptureEndpointModule>();
        builder.Services.AddSingleton<MountedRoutes>();

        // Strict request JSON (contract: unknown fields and wrong types are 400) and bad-request exceptions surface as
        // Problem Details through the exception handler instead of an empty 400.
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow;
            options.SerializerOptions.RespectNullableAnnotations = true;
            options.SerializerOptions.Converters.Add(new InstantJsonConverter());
        });
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);
        builder.Logging.SetMinimumLevel(settings.LogLevel);
        // The framework's request logs include query strings (search text). We log our own, query-free, lines.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        // The framework's exception-handler log writes the full exception message (connection details, user content).
        // Our handler below logs the exception type and stack only.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogLevel.None);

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

        app.UseMiddleware<PublicSchemeMiddleware>();
        app.UseMiddleware<RequestIdMiddleware>();
        app.UseExceptionHandler(errors => errors.Run(async context =>
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Unhandled");
            var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
            if (feature?.Error is BadHttpRequestException bad)
            {
                // Client error (malformed JSON, unknown field, oversized body): never a 500, never echoing the input.
                var status = bad.StatusCode is >= 400 and < 500 ? bad.StatusCode : StatusCodes.Status400BadRequest;
                await Problems.Create(context, status).ExecuteAsync(context);
                return;
            }

            // Type and stack only: exception messages can carry user content or connection details.
            logger.LogError("Unhandled {ExceptionType} {StackTrace}", feature?.Error.GetType().FullName, feature?.Error.StackTrace);
            await Problems.Create(context, ProblemCodes.InternalError).ExecuteAsync(context);
        }));
        // Responses that carry only a status (Kestrel's 413, a routing 405) still get a Problem Details body.
        app.UseStatusCodePages(async context =>
        {
            var http = context.HttpContext;
            await Problems.Create(http, http.Response.StatusCode).ExecuteAsync(http);
        });
        app.UseMiddleware<HostGuardMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<RequestLoggingMiddleware>();

        app.UseStaticFiles();
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<OperationAccessMiddleware>();
        app.UseMiddleware<CsrfMiddleware>();

        app.MapHealthEndpoints();
        app.MapEndpointModules();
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
        }).AllowAnonymous();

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
            if (reserved && context.RequestServices.GetRequiredService<MountedRoutes>().AllowedMethods(path) is { Count: > 0 } allowed
                && !allowed.Contains(context.Request.Method, StringComparer.OrdinalIgnoreCase))
            {
                // A real route, but not for this verb.
                context.Response.Headers.Allow = string.Join(", ", allowed);
                await Problems.Create(context, ProblemCodes.MethodNotAllowed).ExecuteAsync(context);
                return;
            }

            var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
            if (reserved || !index.Exists || !HttpMethods.IsGet(context.Request.Method))
            {
                await Problems.Create(context, ProblemCodes.NotFound).ExecuteAsync(context);
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(index);
        }).AllowAnonymous();
    }
}
