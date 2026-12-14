using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CaptureHub.Application.Auth;
using CaptureHub.Application.Security;
using CaptureHub.Domain.Security;
using CaptureHub.Host.Cli;
using CaptureHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NodaTime.Testing;

namespace CaptureHub.Tests.Integration.Support;

/// <summary>
/// A real Host over a real database, reached over an https origin so Secure cookies flow like they do in a browser,
/// with owners created through the real operator CLI.
/// </summary>
public sealed class AuthHarness : IAsyncDisposable
{
    public const string Origin = "https://localhost";
    public const string StrongPassword = "correct horse battery staple";

    private readonly PostgresFixture _postgres;

    private AuthHarness(PostgresFixture postgres, string connection, HostFactory host, FakeClock clock)
    {
        _postgres = postgres;
        Connection = connection;
        Host = host;
        Clock = clock;
    }

    public string Connection { get; }

    public HostFactory Host { get; }

    public FakeClock Clock { get; }

    public static async Task<AuthHarness> StartAsync(PostgresFixture postgres, Action<AuthOptions>? tune = null, Action<IServiceCollection>? configureServices = null)
    {
        var connection = await postgres.CreateMigratedDatabaseAsync();
        var clock = new FakeClock(Instant.FromUtc(2026, 12, 14, 9, 0));
        var host = new HostFactory(connection, publicOrigin: Origin, configureServices: services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
            if (tune is not null)
            {
                services.Configure(tune);
            }

            configureServices?.Invoke(services);
        });
        return new AuthHarness(postgres, connection, host, clock);
    }

    /// <summary>Creates an owner through the same code path as `docker compose run app owner create`.</summary>
    public async Task<(int ExitCode, string Output, string Error)> RunOwnerCliAsync(string verb, string username, string password)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var overrides = new Dictionary<string, string?>
        {
            ["PUBLIC_ORIGIN"] = Origin,
            ["DB_CONNECTION"] = Connection,
            ["DATA_ROOT"] = Host.DataRoot,
            ["ASPNETCORE_ENVIRONMENT"] = "Testing",
        };
        var exit = await Cli.TryRunAsync(["owner", verb, username], overrides, new StringReader(password + "\n"), stdout, stderr);
        return (exit ?? -1, stdout.ToString(), stderr.ToString());
    }

    public async Task<Guid> CreateOwnerAsync(string username, string password = StrongPassword)
    {
        var (exit, output, error) = await RunOwnerCliAsync("create", username, password);
        Assert.True(exit == 0, $"owner create failed ({exit}): {error}");
        var id = output.Split("ID ")[1].TrimEnd(')', '.', '\r', '\n', ' ');
        return Guid.Parse(id);
    }

    public Browser NewBrowser() => new(Host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri(Origin),
        HandleCookies = true,
        AllowAutoRedirect = false,
    }));

    /// <summary>A client that holds no cookie jar and replays one cookie value, as a thief or a stale tab would.</summary>
    public Browser ReplayCookie(string name, string value)
    {
        var client = Host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(Origin),
            HandleCookies = false,
            AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("Cookie", $"{name}={value}");
        return new Browser(client);
    }

    public AppDbContext Db() => PostgresFixture.NewContext(Connection);

    /// <summary>
    /// Stands in for token minting (which arrives in T14): stores a token for the owner and returns the raw value a script
    /// would hold. The stored row is exactly what the validator reads in production.
    /// </summary>
    public async Task<string> MintTokenAsync(Guid ownerId, IEnumerable<string> scopes, Duration? lifetime = null, bool revoked = false)
    {
        var minted = ApiTokenFormat.Mint();
        var now = Clock.GetCurrentInstant();
        await using var db = Db();
        db.ApiTokens.Add(new ApiToken
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Name = "test token",
            Prefix = minted.Prefix,
            Hash = minted.Hash,
            Scopes = [.. scopes],
            CreatedAt = now,
            ExpiresAt = lifetime is { } span ? now + span : null,
            RevokedAt = revoked ? now : null,
        });
        await db.SaveChangesAsync();
        return minted.Token;
    }

    /// <summary>A client that presents a bearer token and nothing else: no cookie jar, no Origin (a script, not a browser).</summary>
    public HttpClient NewTokenClient(string? token)
    {
        var client = Host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(Origin),
            HandleCookies = false,
            AllowAutoRedirect = false,
        });
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    public async ValueTask DisposeAsync() => await Host.DisposeAsync();

    /// <summary>One simulated browser: its own cookie jar, sends Origin like a real one.</summary>
    public sealed class Browser(HttpClient client) : IDisposable
    {
        public HttpClient Client { get; } = client;

        public async Task<string> GetCsrfAsync()
        {
            using var response = await Client.GetAsync("/api/v1/auth/csrf");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("csrfToken").GetString()!;
        }

        public Task<HttpResponseMessage> PostAsync(string path, object? body, string? csrf, string? origin = Origin) =>
            SendAsync(HttpMethod.Post, path, body is null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), csrf, origin);

        public Task<HttpResponseMessage> PostRawAsync(string path, string rawJson, string? csrf, string? origin = Origin) =>
            SendAsync(HttpMethod.Post, path, new StringContent(rawJson, Encoding.UTF8, "application/json"), csrf, origin);

        public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null, null, null);

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, string? csrf, string? origin)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            if (csrf is not null)
            {
                request.Headers.Add("X-CSRF-Token", csrf);
            }

            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            return await Client.SendAsync(request);
        }

        /// <summary>Fetches an anonymous token and signs in; returns the response and the session body when successful.</summary>
        public async Task<(HttpResponseMessage Response, SessionBody? Session)> LoginAsync(string username, string password)
        {
            var csrf = await GetCsrfAsync();
            var response = await PostAsync("/api/v1/auth/login", new { username, password }, csrf);
            SessionBody? session = null;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                session = await response.Content.ReadFromJsonAsync<SessionBody>(JsonOptions);
            }

            return (response, session);
        }

        public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

        public void Dispose() => Client.Dispose();
    }

    public sealed record SessionBody(Guid OwnerId, string Username, string CsrfToken);

    public static async Task<JsonDocument> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>The Set-Cookie header lines for one cookie name.</summary>
    public static string? SetCookie(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal))
            : null;

    public static string CookieValue(string setCookie) => setCookie.Split(';')[0].Split('=', 2)[1];
}
