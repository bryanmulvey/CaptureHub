using Microsoft.AspNetCore.Routing.Template;

namespace CaptureHub.Host.Api;

/// <summary>
/// Which verbs the mounted contract operations accept at a path. The SPA fallback matches every method, so without this a
/// wrong verb on a real API route would read as "not found"; with it the answer is 405 and an <c>Allow</c> header.
/// </summary>
public sealed class MountedRoutes(EndpointDataSource endpoints)
{
    private readonly Lazy<IReadOnlyList<(TemplateMatcher Matcher, IReadOnlyList<string> Methods)>> _routes = new(() =>
    [
        .. endpoints.Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<OperationMetadata>() is not null)
            .Select(e => (
                new TemplateMatcher(TemplateParser.Parse(e.RoutePattern.RawText!), []),
                (IReadOnlyList<string>)e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.ToList())),
    ]);

    /// <summary>The distinct methods of every mounted operation whose route matches the path (empty when none does).</summary>
    public IReadOnlyList<string> AllowedMethods(PathString path) =>
    [
        .. _routes.Value
            .Where(route => route.Matcher.TryMatch(path, new RouteValueDictionary()))
            .SelectMany(route => route.Methods)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal),
    ];
}
