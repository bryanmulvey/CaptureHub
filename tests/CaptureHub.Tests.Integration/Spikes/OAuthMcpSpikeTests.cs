using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CaptureHub.Spike.OAuthMcp;
using ModelContextProtocol;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CaptureHub.Tests.Integration.Spikes;

/// <summary>
/// T01 spike 2: OpenIddict (authorization server) + the official MCP C# SDK (resource server), driven end to end by the
/// SDK's own OAuth-capable client, plus hand-driven protocol attacks. Throwaway host in spikes/; production wiring is task T15.
/// Findings are written up in docs/decisions/spike-02-oauth-mcp.md.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OAuthMcpSpikeTests(PostgresFixture postgres)
{
    private async Task<SpikeServer.Running> StartAsync(bool stateless = true) =>
        await SpikeServer.StartAsync(await postgres.CreateDatabaseAsync(), stateless);

    private delegate Task<AuthorizationResult?> Callback(AuthorizationCallbackContext context, CancellationToken ct);

    /// <summary>Drives the authorization endpoint like a browser would: log in once, follow the authorize URL, capture the redirect.</summary>
    private static Callback Browser(Uri baseUri, string user, List<Uri>? seenAuthorizeUris = null) =>
        async (context, ct) =>
        {
            seenAuthorizeUris?.Add(context.AuthorizationUri);
            using var browser = NewBrowser(baseUri);
            (await browser.GetAsync($"/test-login?user={user}", ct)).EnsureSuccessStatusCode();
            using var response = await browser.GetAsync(context.AuthorizationUri, ct);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect,
                $"authorize returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)} for {context.AuthorizationUri}");
            var query = HttpUtility.ParseQueryString(response.Headers.Location!.Query);
            Assert.NotNull(query["code"]);
            return new AuthorizationResult { Code = query["code"]!, State = query["state"], Iss = query["iss"] };
        };

    private static HttpClient NewBrowser(Uri baseUri) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer() }) { BaseAddress = baseUri };

    private static HttpClientTransport Transport(SpikeServer.Running server, Callback callback, Func<IEnumerable<string>, IEnumerable<string>?>? scopeSelector = null) =>
        new(new HttpClientTransportOptions
        {
            Endpoint = server.McpUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            OAuth = new ClientOAuthOptions
            {
                ClientId = SpikeServer.ClientId,
                RedirectUri = new Uri(SpikeServer.RedirectUri),
                Scopes = [SpikeServer.ScopeTools],
                AuthorizationCallbackHandler = (c, ct) => callback(c, ct),
                ScopeSelector = scopeSelector is null ? null : s => scopeSelector(s ?? []),
            },
        });

    private static IEnumerable<string>? OnlyTools(IEnumerable<string> offered) =>
        offered.Where(s => s is SpikeServer.ScopeTools or "offline_access");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sdk_client_discovers_authenticates_and_calls_tools_through_oauth_code_pkce(bool stateless)
    {
        await using var server = await StartAsync(stateless);
        var authorizeUris = new List<Uri>();

        await using var client = await McpClient.CreateAsync(Transport(server, Browser(server.BaseUri, "alice", authorizeUris), OnlyTools));

        Assert.False(string.IsNullOrEmpty(client.NegotiatedProtocolVersion));
        Console.WriteLine($"SPIKE2 stateless={stateless} negotiated MCP protocol version: {client.NegotiatedProtocolVersion}");

        var tools = await client.ListToolsAsync();
        Assert.Equal(["echo", "whoami"], tools.Select(t => t.Name).Order().ToArray());

        var echo = await client.CallToolAsync("echo", new Dictionary<string, object?> { ["message"] = "hello" });
        Assert.Equal("hello", Assert.IsType<TextContentBlock>(Assert.Single(echo.Content)).Text);

        var whoami = await client.CallToolAsync("whoami");
        Assert.Equal("sub=alice;scopes=mcp:tools offline_access", Assert.IsType<TextContentBlock>(Assert.Single(whoami.Content)).Text);

        var authorize = Assert.Single(authorizeUris);
        var query = HttpUtility.ParseQueryString(authorize.Query);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.Equal(server.McpUri.ToString(), query["resource"]);
        Console.WriteLine($"SPIKE2 authorize request: resource={query["resource"]} scope={query["scope"]}");
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "2025-11-25")]
    [InlineData(true, "2026-07-28")]
    [InlineData(false, null)]
    [InlineData(false, "2025-11-25")]
    [InlineData(false, "2026-07-28")]
    public async Task Protocol_revision_matrix_records_what_each_server_mode_and_client_pin_negotiates(bool stateless, string? clientPin)
    {
        await using var server = await StartAsync(stateless);
        var options = clientPin is null ? null : new McpClientOptions { ProtocolVersion = clientPin };
        string outcome;
        try
        {
            await using var client = await McpClient.CreateAsync(Transport(server, Browser(server.BaseUri, "alice"), OnlyTools), options);
            var echo = await client.CallToolAsync("echo", new Dictionary<string, object?> { ["message"] = "m" });
            Assert.Equal("m", Assert.IsType<TextContentBlock>(Assert.Single(echo.Content)).Text);
            outcome = $"negotiated {client.NegotiatedProtocolVersion}";
        }
        catch (Exception ex) when (ex is McpException or HttpRequestException or InvalidOperationException)
        {
            outcome = $"FAILED {ex.GetType().Name}: {ex.Message.Split('\n')[0]}";
        }

        Console.WriteLine($"SPIKE2 matrix stateless={stateless} clientPin={clientPin ?? "none"} => {outcome}");

        // Only a stateless server can serve the handshake-free 2026-07-28 revision, which is why Capture Hub is stateless.
        // Every other combination negotiates successfully, so one server build serves old and new MCP clients.
        var expectSuccess = stateless || clientPin != "2026-07-28";
        Assert.Equal(expectSuccess, outcome.StartsWith("negotiated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Default_client_scope_selection_requests_every_scope_the_resource_advertises()
    {
        // MCP scope strategy: WWW-Authenticate scope, then protected-resource scopes_supported, then client fallback.
        // So a stock client asks for everything advertised. Least privilege therefore has to be enforced by the
        // authorization server's consent step, not assumed from the client (carried into T15 acceptance criteria).
        await using var server = await StartAsync();
        await using var client = await McpClient.CreateAsync(Transport(server, Browser(server.BaseUri, "alice")));
        var whoami = await client.CallToolAsync("whoami");
        Assert.Equal("sub=alice;scopes=mcp:admin mcp:tools offline_access", Assert.IsType<TextContentBlock>(Assert.Single(whoami.Content)).Text);
    }

    [Fact]
    public async Task Unauthenticated_mcp_request_gets_401_with_resource_metadata_challenge_and_metadata_documents_resolve()
    {
        await using var server = await StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseUri };

        using var response = await http.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Contains("resource_metadata=", challenge.Parameter);

        var protectedResource = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal(server.McpUri.ToString(), protectedResource.GetProperty("resource").GetString());
        var authorizationServer = protectedResource.GetProperty("authorization_servers")[0].GetString()!;

        var asMetadata = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server");
        // RFC 8414 3.3: the SDK compares these strings exactly, so the issuer must be configured identically in both places.
        Assert.Equal(authorizationServer, asMetadata.GetProperty("issuer").GetString());
        Assert.Contains("S256", asMetadata.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()));
        var grants = asMetadata.GetProperty("grant_types_supported").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(["authorization_code", "refresh_token"], grants.Order().ToArray());
    }

    // ---- hand-driven protocol attacks --------------------------------------------------------------------------------

    private sealed record Authorized(string Code, string Verifier);

    private static (string Verifier, string Challenge) NewPkce()
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (verifier, challenge);
    }

    private static async Task<(HttpResponseMessage Response, string Verifier)> AuthorizeAsync(
        SpikeServer.Running server, string scope, string? resource = null, string redirectUri = SpikeServer.RedirectUri, bool pkce = true)
    {
        using var browser = NewBrowser(server.BaseUri);
        (await browser.GetAsync("/test-login?user=alice")).EnsureSuccessStatusCode();
        var (verifier, challenge) = NewPkce();
        var query = HttpUtility.ParseQueryString(string.Empty);
        query["response_type"] = "code";
        query["client_id"] = SpikeServer.ClientId;
        query["redirect_uri"] = redirectUri;
        query["scope"] = scope;
        query["state"] = "xyz";
        query["resource"] = resource ?? server.McpUri.ToString();
        if (pkce)
        {
            query["code_challenge"] = challenge;
            query["code_challenge_method"] = "S256";
        }

        return (await browser.GetAsync($"/connect/authorize?{query}"), verifier);
    }

    private static async Task<Authorized> AuthorizedAsync(SpikeServer.Running server, string scope, string? resource = null)
    {
        var (response, verifier) = await AuthorizeAsync(server, scope, resource);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var code = HttpUtility.ParseQueryString(response.Headers.Location!.Query)["code"];
        return new Authorized(code!, verifier);
    }

    private static Task<HttpResponseMessage> TokenAsync(SpikeServer.Running server, Dictionary<string, string> form) =>
        new HttpClient().PostAsync(new Uri(server.BaseUri, "connect/token"), new FormUrlEncodedContent(form));

    private static Dictionary<string, string> CodeExchange(SpikeServer.Running server, Authorized a, string? verifier = null, string? resource = null) => new()
    {
        ["grant_type"] = "authorization_code",
        ["code"] = a.Code,
        ["redirect_uri"] = SpikeServer.RedirectUri,
        ["client_id"] = SpikeServer.ClientId,
        ["code_verifier"] = verifier ?? a.Verifier,
        ["resource"] = resource ?? server.McpUri.ToString(),
    };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<HttpResponseMessage> McpPostAsync(SpikeServer.Running server, string? bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, server.McpUri)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await new HttpClient().SendAsync(request);
    }

    [Fact]
    public async Task Authorization_requests_without_pkce_or_with_unregistered_redirect_or_resource_are_rejected()
    {
        await using var server = await StartAsync();

        var (noPkce, _) = await AuthorizeAsync(server, "mcp:tools", pkce: false);
        Assert.Equal(HttpStatusCode.BadRequest, noPkce.StatusCode);
        Assert.Contains("invalid_request", await noPkce.Content.ReadAsStringAsync());

        var (badRedirect, _) = await AuthorizeAsync(server, "mcp:tools", redirectUri: "http://127.0.0.1:7777/callback/../evil");
        Assert.Equal(HttpStatusCode.BadRequest, badRedirect.StatusCode);

        var (otherHost, _) = await AuthorizeAsync(server, "mcp:tools", redirectUri: "http://evil.example/callback");
        Assert.Equal(HttpStatusCode.BadRequest, otherHost.StatusCode);

        var (unknownResource, _) = await AuthorizeAsync(server, "mcp:tools", resource: "https://not-registered.example/");
        Assert.Equal(HttpStatusCode.BadRequest, unknownResource.StatusCode);
        Assert.Contains("invalid_target", await unknownResource.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Code_exchange_rejects_wrong_verifier_and_replayed_codes_and_replay_revokes_the_issued_token()
    {
        await using var server = await StartAsync();

        var wrong = await AuthorizedAsync(server, "mcp:tools");
        using var badVerifier = await TokenAsync(server, CodeExchange(server, wrong, verifier: NewPkce().Verifier));
        Assert.Equal(HttpStatusCode.BadRequest, badVerifier.StatusCode);
        Assert.Contains("invalid_grant", await badVerifier.Content.ReadAsStringAsync());

        var good = await AuthorizedAsync(server, "mcp:tools");
        using var first = await TokenAsync(server, CodeExchange(server, good));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var access = (await JsonAsync(first)).GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await McpPostAsync(server, access)).StatusCode);

        using var replay = await TokenAsync(server, CodeExchange(server, good));
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Contains("invalid_grant", await replay.Content.ReadAsStringAsync());

        // OpenIddict revokes the tokens issued from a replayed code; with entry validation on, the access token dies.
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpPostAsync(server, access)).StatusCode);
    }

    [Fact]
    public async Task Tokens_for_another_audience_or_without_the_required_scope_or_garbage_are_refused_by_the_mcp_endpoint()
    {
        await using var server = await StartAsync();

        var otherAudience = await AuthorizedAsync(server, "mcp:tools", SpikeServer.OtherResource);
        using var otherToken = await TokenAsync(server, CodeExchange(server, otherAudience, resource: SpikeServer.OtherResource));
        Assert.Equal(HttpStatusCode.OK, otherToken.StatusCode);
        using var wrongAudience = await McpPostAsync(server, (await JsonAsync(otherToken)).GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudience.StatusCode);

        var adminOnly = await AuthorizedAsync(server, "mcp:admin");
        using var adminToken = await TokenAsync(server, CodeExchange(server, adminOnly));
        using var noScope = await McpPostAsync(server, (await JsonAsync(adminToken)).GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, noScope.StatusCode);
        Assert.Contains("insufficient_scope", Assert.Single(noScope.Headers.WwwAuthenticate).Parameter);

        foreach (var junk in new[] { "ch_pat_0123456789abcdef", "a.b.c", new string('x', 4096), string.Empty })
        {
            using var response = await McpPostAsync(server, junk);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Refresh_tokens_rotate_and_reuse_of_a_rotated_token_revokes_the_whole_grant_and_revocation_kills_access_tokens()
    {
        await using var server = await StartAsync();
        var authorized = await AuthorizedAsync(server, "mcp:tools offline_access");
        using var exchange = await TokenAsync(server, CodeExchange(server, authorized));
        var tokens = await JsonAsync(exchange);
        var refresh1 = tokens.GetProperty("refresh_token").GetString()!;
        var access1 = tokens.GetProperty("access_token").GetString()!;
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 890, 900); // 15 minute lifetime, minus elapsed seconds

        using var rotated = await TokenAsync(server, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh1, ["client_id"] = SpikeServer.ClientId });
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var tokens2 = await JsonAsync(rotated);
        var refresh2 = tokens2.GetProperty("refresh_token").GetString()!;
        var access2 = tokens2.GetProperty("access_token").GetString()!;
        Assert.NotEqual(refresh1, refresh2);
        Assert.Equal(HttpStatusCode.OK, (await McpPostAsync(server, access2)).StatusCode);

        // Replaying the rotated-out refresh token is theft evidence: refused, and the whole authorization is revoked.
        using var reuse = await TokenAsync(server, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh1, ["client_id"] = SpikeServer.ClientId });
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
        using var afterReuse = await TokenAsync(server, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh2, ["client_id"] = SpikeServer.ClientId });
        Assert.Equal(HttpStatusCode.BadRequest, afterReuse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpPostAsync(server, access2)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpPostAsync(server, access1)).StatusCode);

        // Explicit revocation of a still-valid access token takes effect immediately.
        var fresh = await AuthorizedAsync(server, "mcp:tools");
        using var freshExchange = await TokenAsync(server, CodeExchange(server, fresh));
        var freshAccess = (await JsonAsync(freshExchange)).GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await McpPostAsync(server, freshAccess)).StatusCode);
        using var revoke = await new HttpClient().PostAsync(new Uri(server.BaseUri, "connect/revoke"),
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = freshAccess, ["client_id"] = SpikeServer.ClientId }));
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpPostAsync(server, freshAccess)).StatusCode);
    }

    [Fact]
    public async Task Openiddict_tables_and_columns_can_follow_the_snake_case_convention_shared_with_the_application_schema()
    {
        await using var server = await StartAsync();
        await using var scope = server.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpikeDbContext>();
        var columns = await db.Database.SqlQueryRaw<string>(
            "SELECT table_name || '.' || column_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'public' ORDER BY 1").ToListAsync();
        Console.WriteLine($"SPIKE2 tables: {string.Join(',', columns.Select(c => c.Split('.')[0]).Distinct())}");
        Assert.NotEmpty(columns);
        Assert.All(columns, c => Assert.Matches("^[a-z0-9_]+\\.[a-z0-9_]+$", c));
        Assert.Contains("oauth_tokens.reference_id", columns);
        Assert.Contains("oauth_applications.client_id", columns);
    }
}
