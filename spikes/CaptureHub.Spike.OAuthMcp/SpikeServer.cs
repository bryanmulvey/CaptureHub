using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace CaptureHub.Spike.OAuthMcp;

/// <summary>
/// Throwaway wiring that proves OpenIddict (authorization server + validation) and the official MCP SDK
/// (resource server) work together on this stack. The production wiring is task T15.
/// </summary>
public static class SpikeServer
{
    public const string ClientId = "spike-client";
    public const string RedirectUri = "http://127.0.0.1:7777/callback";
    public const string ScopeTools = "mcp:tools";
    public const string ScopeAdmin = "mcp:admin";
    public const string OtherResource = "https://other.example/api";

    public sealed record Running(WebApplication App, Uri BaseUri) : IAsyncDisposable
    {
        public Uri McpUri => new(BaseUri, "mcp");

        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    public static async Task<Running> StartAsync(string connectionString, bool stateless = true)
    {
        var port = FreePort();
        var baseUri = new Uri($"http://127.0.0.1:{port}/");
        var mcpUri = new Uri(baseUri, "mcp");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(baseUri.ToString());
        builder.Logging.ClearProviders();

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddDbContext<SpikeDbContext>(options =>
        {
            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
            options.UseOpenIddict();
        });

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options => options.LoginPath = "/login")
            .AddMcp(options =>
            {
                options.Events.OnResourceMetadataRequest = context =>
                {
                    context.ResourceMetadata = new ProtectedResourceMetadata
                    {
                        Resource = mcpUri.ToString(),
                        AuthorizationServers = [baseUri.ToString()],
                        ScopesSupported = [ScopeTools, ScopeAdmin],
                        BearerMethodsSupported = ["header"],
                    };
                    return Task.CompletedTask;
                };
            });

        builder.Services.AddOpenIddict()
            .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<SpikeDbContext>())
            .AddServer(options =>
            {
                options.SetAuthorizationEndpointUris("/connect/authorize")
                    .SetTokenEndpointUris("/connect/token")
                    .SetRevocationEndpointUris("/connect/revoke");
                options.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
                options.RequireProofKeyForCodeExchange();
                options.RegisterScopes(Scopes.OfflineAccess, ScopeTools, ScopeAdmin);
                options.RegisterResources(mcpUri.ToString(), OtherResource);
                options.SetAccessTokenLifetime(TimeSpan.FromMinutes(15));
                options.SetRefreshTokenLifetime(TimeSpan.FromDays(30));
                options.SetRefreshTokenReuseLeeway(TimeSpan.Zero);
                options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
                options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .DisableTransportSecurityRequirement();
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.EnableAuthorizationEntryValidation();
                options.EnableTokenEntryValidation();
                options.AddAudiences(mcpUri.ToString());
                options.UseAspNetCore();
            });

        builder.Services.AddAuthorization(options =>
            options.AddPolicy("mcp", policy => policy
                .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.HasScope(ScopeTools))));
        builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, McpAuthorizationResultHandler>();

        builder.Services.AddMcpServer().WithHttpTransport(options => options.Stateless = stateless).WithTools<McpSpikeTools>();

        var app = builder.Build();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SpikeDbContext>();
            await db.Database.EnsureCreatedAsync();
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            await applications.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = ClientId,
                ClientType = ClientTypes.Public,
                ConsentType = ConsentTypes.Implicit,
                DisplayName = "Spike MCP client",
                RedirectUris = { new Uri(RedirectUri) },
                Permissions =
                {
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.Endpoints.Revocation,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.GrantTypes.RefreshToken,
                    Permissions.ResponseTypes.Code,
                    Permissions.Prefixes.Scope + Scopes.OfflineAccess,
                    Permissions.Prefixes.Scope + ScopeTools,
                    Permissions.Prefixes.Scope + ScopeAdmin,
                    Permissions.Prefixes.Resource + mcpUri,
                    Permissions.Prefixes.Resource + OtherResource,
                },
                Requirements = { Requirements.Features.ProofKeyForCodeExchange },
            });
        }

        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/test-login", async (HttpContext context, string user) =>
        {
            var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
            identity.AddClaim(new Claim(Claims.Subject, user));
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.NoContent();
        });

        app.MapMethods("/connect/authorize", ["GET", "POST"], async (HttpContext context) =>
        {
            var request = context.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("OpenIddict request missing");
            var login = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (!login.Succeeded)
            {
                return Results.Challenge(
                    new AuthenticationProperties { RedirectUri = context.Request.PathBase + context.Request.Path + context.Request.QueryString },
                    [CookieAuthenticationDefaults.AuthenticationScheme]);
            }

            var principal = BuildPrincipal(login.Principal!.FindFirstValue(Claims.Subject)!, request.GetScopes(), request.GetResources());
            return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapPost("/connect/token", async (HttpContext context) =>
        {
            var request = context.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("OpenIddict request missing");
            if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            {
                throw new InvalidOperationException("unsupported grant");
            }

            var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            return Results.SignIn(result.Principal!, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapMcp("/mcp").RequireAuthorization("mcp");

        await app.StartAsync();
        return new Running(app, baseUri);
    }

    private static ClaimsPrincipal BuildPrincipal(string subject, IEnumerable<string> scopes, IEnumerable<string> resources)
    {
        var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, subject);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(scopes);
        principal.SetResources(resources);
        principal.SetDestinations(_ => [Destinations.AccessToken]);
        return principal;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>Turns authorization failures on /mcp into MCP-compliant challenges (resource_metadata hint, insufficient_scope).</summary>
internal sealed class McpAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Challenged)
        {
            await context.ChallengeAsync(McpAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        if (authorizeResult.Forbidden)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", scope=\"{SpikeServer.ScopeTools}\"";
            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
