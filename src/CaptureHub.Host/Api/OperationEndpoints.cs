using CaptureHub.Application.Api;
using CaptureHub.Host.Auth;

namespace CaptureHub.Host.Api;

/// <summary>Endpoint metadata tying a route to its contract operation, so the access rules can find it.</summary>
public sealed record OperationMetadata(OperationInfo Operation);

/// <summary>A group of endpoints that registers itself. Production features and test-only probes both plug in this way.</summary>
public interface IEndpointModule
{
    void Map(IEndpointRouteBuilder endpoints);
}

public static class OperationEndpoints
{
    /// <summary>
    /// Registers a handler for a contract operation. The route, method, credential kinds, CSRF requirement and operation ID all
    /// come from <see cref="OperationCatalog"/> (generated from the contract), so a handler cannot be mounted at the wrong path,
    /// with the wrong verb, or with weaker protection than the contract declares. The operation's scopes are enforced by
    /// <see cref="OperationAccessMiddleware"/> before the handler runs.
    /// </summary>
    public static RouteHandlerBuilder MapOperation(this IEndpointRouteBuilder endpoints, string operationId, Delegate handler)
    {
        if (!OperationCatalog.ById.TryGetValue(operationId, out var operation))
        {
            throw new InvalidOperationException($"'{operationId}' is not an operation in contracts/openapi.yaml.");
        }

        var builder = endpoints
            .MapMethods(operation.FullPath, [operation.Method], handler)
            .WithName(operation.OperationId)
            .WithMetadata(new OperationMetadata(operation));

        if (operation.IsPublic)
        {
            builder.AllowAnonymous();
        }

        if (operation.IsUnsafe)
        {
            builder.RequireCsrf();
        }

        return builder;
    }

    /// <summary>Maps every registered module. Called once, before the SPA fallback is mapped.</summary>
    public static void MapEndpointModules(this WebApplication app)
    {
        foreach (var module in app.Services.GetServices<IEndpointModule>())
        {
            module.Map(app);
        }
    }
}
