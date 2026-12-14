using System.Net;
using CaptureHub.Application.Api;
using CaptureHub.Host.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CaptureHub.Tests.Integration.Isolation.IsolationWorld;

namespace CaptureHub.Tests.Integration.Isolation;

/// <summary>
/// The cross-owner and access-rule walker (T03). It reads the live route table and checks every contract operation the Host
/// has mounted, so isolation is verified everywhere an operation exists rather than only where someone remembered to look.
/// Tasks T04 onward make it grow: a newly mounted operation is walked automatically, and one that needs inputs the walker does
/// not know fails with a message naming what to add.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OperationWalkerTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Every_mounted_operation_sits_at_its_contract_route_with_its_contract_verb()
    {
        await using var world = await StartAsync(postgres);
        var registered = world.RegisteredOperations();

        Assert.NotEmpty(registered);
        foreach (var (operation, endpoint) in registered)
        {
            Assert.Equal(operation.FullPath, "/" + endpoint.RoutePattern.RawText!.TrimStart('/'));
            var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods;
            Assert.Equal([operation.Method], methods);
            Assert.Equal(operation.OperationId, endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.EndpointNameMetadata>()!.EndpointName);
            Assert.Equal(operation.IsPublic, endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null);
            Assert.Equal(operation.IsUnsafe, endpoint.Metadata.GetMetadata<CsrfRequiredMetadata>() is not null);
        }
    }

    [Fact]
    public async Task No_route_under_the_api_base_bypasses_the_operation_catalog()
    {
        await using var world = await StartAsync(postgres);
        var stray = world.Harness.Host.Services
            .GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith(OperationCatalog.BasePath, StringComparison.Ordinal))
            .Where(e => e.Metadata.GetMetadata<CaptureHub.Host.Api.OperationMetadata>() is null)
            .Select(e => e.RoutePattern.RawText);
        Assert.Empty(stray);
    }

    [Fact]
    public async Task Every_mounted_operation_enforces_authentication_credentials_scopes_and_csrf_before_its_handler()
    {
        await using var world = await StartAsync(postgres);
        var failures = new List<string>();
        var checkedOperations = 0;

        foreach (var (operation, _) in world.RegisteredOperations().Where(o => !o.Operation.IsPublic))
        {
            checkedOperations++;
            var path = Expand(operation, world.Alice.Ids);
            var before = world.Log.Count(operation.OperationId);

            // No credential at all.
            using (var anonymous = world.Anonymous())
            {
                await Expect(failures, operation, "anonymous", await anonymous.SendAsync(Request(operation, path)), HttpStatusCode.Unauthorized, "unauthenticated");
            }

            // A presented token that is not valid never falls back to anything else.
            using (var garbage = world.Harness.NewTokenClient("ch_deadbeef_" + new string('x', 43)))
            {
                var response = await garbage.SendAsync(Request(operation, path));
                await Expect(failures, operation, "invalid token", response, HttpStatusCode.Unauthorized, "invalid_token");
                if (!response.Headers.WwwAuthenticate.Any(h => h.Scheme == "Bearer"))
                {
                    failures.Add($"{operation.OperationId}: invalid token 401 lacks WWW-Authenticate: Bearer");
                }
            }

            if (operation.AllowsCookie && operation.IsUnsafe)
            {
                await Expect(failures, operation, "cookie without CSRF token", await world.AsAliceBrowserAsync(Request(operation, path), csrf: false), HttpStatusCode.Forbidden, "csrf_invalid");
                await Expect(failures, operation, "cookie from a foreign origin", await world.AsAliceBrowserAsync(Request(operation, path), origin: "https://evil.example"), HttpStatusCode.Forbidden, "origin_not_allowed");
            }

            if (operation.AllowsPat)
            {
                // Every scope except the ones this operation names: still refused, before the handler.
                var others = Scopes.All.Except(operation.RequiredScopes).ToArray();
                using var wrongScopes = await world.TokenForAsync(world.Alice, others);
                await Expect(failures, operation, "token without the required scope", await wrongScopes.SendAsync(Request(operation, path)), HttpStatusCode.Forbidden, "insufficient_scope");

                // Of several required scopes, holding all but one is not enough (unless the operation is any-of).
                if (!operation.ScopesAnyOf && operation.RequiredScopes.Count > 1)
                {
                    foreach (var missing in operation.RequiredScopes)
                    {
                        using var partial = await world.TokenForAsync(world.Alice, operation.RequiredScopes.Where(s => s != missing).ToArray());
                        await Expect(failures, operation, $"token missing only {missing}", await partial.SendAsync(Request(operation, path)), HttpStatusCode.Forbidden, "insufficient_scope");
                    }
                }
            }
            else
            {
                using var everything = await world.TokenForAsync(world.Alice, Scopes.All.ToArray());
                await Expect(failures, operation, "token on a cookie-only operation", await everything.SendAsync(Request(operation, path)), HttpStatusCode.Forbidden, "credential_not_allowed");
            }

            if (world.Log.Count(operation.OperationId) != before)
            {
                failures.Add($"{operation.OperationId}: a handler ran for a request that should have been rejected first");
            }
        }

        Assert.True(checkedOperations >= 5, "The walker found too few operations to be meaningful.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Every_mounted_operation_that_takes_an_ID_answers_404_for_another_owners_objects_and_changes_nothing()
    {
        await using var world = await StartAsync(postgres);
        var failures = new List<string>();
        var walked = 0;
        var bobBefore = await Snapshot(world);

        foreach (var (operation, _) in world.RegisteredOperations().Where(o => o.Operation.PathParameters.Count > 0))
        {
            walked++;

            // Each parameter foreign on its own (nested resources), then all of them foreign.
            var variants = operation.PathParameters
                .Select(foreign => operation.PathParameters.ToDictionary(p => p, p => p == foreign ? world.Bob.Ids[p] : world.Alice.Ids[p], StringComparer.Ordinal))
                .Append(operation.PathParameters.ToDictionary(p => p, p => world.Bob.Ids[p], StringComparer.Ordinal))
                .ToList();

            foreach (var values in variants)
            {
                var path = Expand(operation, values);
                var label = string.Join(", ", values.Select(v => $"{v.Key}={(world.Bob.Ids[v.Key] == v.Value ? "bob's" : "alice's")}"));

                if (operation.AllowsCookie)
                {
                    var response = await world.AsAliceBrowserAsync(Request(operation, path));
                    var body = await BodyAsync(response);
                    AssertNoLeakSafely(failures, operation, $"browser ({label})", body, world.Bob);
                    await Expect(failures, operation, $"browser ({label})", response, HttpStatusCode.NotFound, "not_found");
                }

                if (operation.AllowsPat)
                {
                    using var token = await world.TokenForAsync(world.Alice, Scopes.All.ToArray());
                    var response = await token.SendAsync(Request(operation, path));
                    var body = await BodyAsync(response);
                    AssertNoLeakSafely(failures, operation, $"token ({label})", body, world.Bob);
                    await Expect(failures, operation, $"token ({label})", response, HttpStatusCode.NotFound, "not_found");
                }
            }
        }

        Assert.True(walked >= 3, "The walker found too few operations with path parameters to be meaningful.");
        Assert.Equal(bobBefore, await Snapshot(world)); // none of the unsafe calls touched Bob's data
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static void AssertNoLeakSafely(List<string> failures, OperationInfo operation, string who, string body, Support.OwnerSeed other)
    {
        if (body.Contains(other.Marker, StringComparison.OrdinalIgnoreCase) || other.Ids.Values.Any(id => body.Contains(id, StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add($"{operation.OperationId} as {who}: the response mentions the other owner's data: {body}");
        }
    }

    private static async Task Expect(List<string> failures, OperationInfo operation, string who, HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != status)
        {
            failures.Add($"{operation.OperationId} as {who}: expected {(int)status} {code}, got {(int)response.StatusCode} {body}");
            return;
        }

        if (response.Content.Headers.ContentType?.MediaType != "application/problem+json" || !body.Contains($"\"code\":\"{code}\"", StringComparison.Ordinal))
        {
            failures.Add($"{operation.OperationId} as {who}: expected problem code {code}, got {body}");
        }
    }

    /// <summary>Bob's rows and their versions, so a walk as Alice can prove it changed nothing of his.</summary>
    private static async Task<string> Snapshot(IsolationWorld world)
    {
        await using var db = world.Harness.Db();
        var notes = await db.Notes.IgnoreQueryFilters().Where(n => n.OwnerId == world.Bob.OwnerId).OrderBy(n => n.Id).Select(n => $"{n.Id}/{n.Version}/{n.Status}/{n.Body}").ToListAsync();
        var items = await db.ChecklistItems.IgnoreQueryFilters().Where(i => i.OwnerId == world.Bob.OwnerId).OrderBy(i => i.Id).Select(i => $"{i.Id}/{i.Text}/{i.Version}").ToListAsync();
        var tags = await db.Tags.IgnoreQueryFilters().Where(t => t.OwnerId == world.Bob.OwnerId).OrderBy(t => t.Id).Select(t => $"{t.Id}/{t.Name}/{t.Version}").ToListAsync();
        var attachments = await db.Attachments.IgnoreQueryFilters().Where(a => a.OwnerId == world.Bob.OwnerId).OrderBy(a => a.Id).Select(a => a.Id.ToString()).ToListAsync();
        return string.Join('\n', notes.Concat(items).Concat(tags).Concat(attachments));
    }
}
