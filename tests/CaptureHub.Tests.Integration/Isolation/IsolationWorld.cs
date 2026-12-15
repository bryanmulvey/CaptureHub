using System.Net;
using System.Text;
using CaptureHub.Host.Api;
using CaptureHub.Tests.Integration.Support;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static CaptureHub.Tests.Integration.Support.AuthHarness;

namespace CaptureHub.Tests.Integration.Isolation;

/// <summary>
/// Two owners with data of every kind, a Host that carries the T03 probe handlers, and clients for each way of calling it:
/// anonymous, a signed-in browser, and tokens with chosen scopes.
/// </summary>
public sealed class IsolationWorld : IAsyncDisposable
{
    private IsolationWorld(AuthHarness harness, ProbeLog log, OwnerSeed alice, OwnerSeed bob, Browser aliceBrowser, string aliceCsrf)
    {
        Harness = harness;
        Log = log;
        Alice = alice;
        Bob = bob;
        AliceBrowser = aliceBrowser;
        AliceCsrf = aliceCsrf;
    }

    public AuthHarness Harness { get; }

    public ProbeLog Log { get; }

    public OwnerSeed Alice { get; }

    public OwnerSeed Bob { get; }

    /// <summary>Alice signed in with a browser session.</summary>
    public Browser AliceBrowser { get; }

    public string AliceCsrf { get; }

    public static async Task<IsolationWorld> StartAsync(PostgresFixture postgres, bool probes = true)
    {
        var log = new ProbeLog();
        var harness = await AuthHarness.StartAsync(postgres, o => o.LoginRequestsPerMinutePerAddress = 1000, services =>
        {
            services.AddSingleton(log);
            if (probes)
            {
                services.AddSingleton<IEndpointModule, ProbeEndpoints>();
            }
        });

        var aliceId = await harness.CreateOwnerAsync("alice");
        var bobId = await harness.CreateOwnerAsync("bob");
        await using var db = harness.Db();
        var alice = await SeedData.SeedAsync(db, aliceId, "alice", harness.Clock.GetCurrentInstant());
        var bob = await SeedData.SeedAsync(db, bobId, "bob", harness.Clock.GetCurrentInstant());

        var browser = harness.NewBrowser();
        var (_, session) = await browser.LoginAsync("alice", StrongPassword);
        return new IsolationWorld(harness, log, alice, bob, browser, session!.CsrfToken);
    }

    /// <summary>Every contract operation the Host has actually mounted, read from the live route table.</summary>
    public IReadOnlyList<(CaptureHub.Application.Api.OperationInfo Operation, RouteEndpoint Endpoint)> RegisteredOperations()
    {
        var endpoints = Harness.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        return
        [
            .. endpoints
                .Select(e => (Operation: e.Metadata.GetMetadata<OperationMetadata>()?.Operation, Endpoint: e))
                .Where(x => x.Operation is not null)
                .Select(x => (x.Operation!, x.Endpoint))
                .OrderBy(x => x.Item1.OperationId, StringComparer.Ordinal),
        ];
    }

    public async Task<HttpClient> TokenForAsync(OwnerSeed owner, params string[] scopes) =>
        Harness.NewTokenClient(await Harness.MintTokenAsync(owner.OwnerId, scopes));

    public HttpClient Anonymous() => Harness.NewTokenClient(null);

    /// <summary>Expands a contract path template with the given parameter values.</summary>
    public static string Expand(CaptureHub.Application.Api.OperationInfo operation, IReadOnlyDictionary<string, string> values)
    {
        var path = operation.FullPath;
        foreach (var parameter in operation.PathParameters)
        {
            Assert.True(values.TryGetValue(parameter, out var value), $"{operation.OperationId}: no seeded value for path parameter '{parameter}'. Seed one in SeedData/OwnerSeed.Ids.");
            path = path.Replace("{" + parameter + "}", value, StringComparison.Ordinal);
        }

        return path;
    }

    /// <summary>
    /// A body that passes the operation's own validation and would change the target if the handler wrongly acted on it, so
    /// "foreign object" requests prove 404 rather than being stopped earlier by a validation error. Operations that take a
    /// body and have none here are walked with <c>{}</c>; add one when an operation's body validation would answer first.
    /// </summary>
    public static string SampleBody(string operationId) => operationId switch
    {
        "updateNote" => "{\"body\":\"hijacked\"}",
        "createNote" => "{\"body\":\"walker\"}",
        "createTag" => "{\"name\":\"walker\"}",
        "capture" => "{\"clientMutationId\":\"6b1f1c52-7a0d-4c3e-9d57-0d2f2a0c1e11\",\"text\":\"walker\"}",
        "updateTag" => "{\"name\":\"hijacked\"}",
        _ => "{}",
    };

    public static HttpRequestMessage Request(CaptureHub.Application.Api.OperationInfo operation, string path, string? body = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(operation.Method), path);
        if (operation.IsUnsafe)
        {
            request.Content = new StringContent(body ?? SampleBody(operation.OperationId), Encoding.UTF8, "application/json");
        }

        if (operation.RequiresIfMatch)
        {
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        }

        return request;
    }

    /// <summary>Sends as Alice's browser with the CSRF token and a matching Origin, as the web app would.</summary>
    public async Task<HttpResponseMessage> AsAliceBrowserAsync(HttpRequestMessage request, bool csrf = true, string? origin = Origin)
    {
        if (csrf)
        {
            request.Headers.Add("X-CSRF-Token", AliceCsrf);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await AliceBrowser.Client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        AliceBrowser.Dispose();
        await Harness.DisposeAsync();
    }

    public static async Task<string> BodyAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

    public static void AssertNoLeak(string body, OwnerSeed other)
    {
        Assert.DoesNotContain(other.Marker, body, StringComparison.OrdinalIgnoreCase);
        foreach (var id in other.Ids.Values)
        {
            Assert.DoesNotContain(id, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string? context = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{context}: expected {(int)status} {code} but got {(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = System.Text.Json.JsonDocument.Parse(body);
        Assert.True(json.RootElement.GetProperty("code").GetString() == code, $"{context}: expected code {code} but got {body}");
        Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("traceId").GetString()));
    }
}
