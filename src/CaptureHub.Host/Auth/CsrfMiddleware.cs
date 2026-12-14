using CaptureHub.Application.Api;
using CaptureHub.Host.Configuration;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Net.Http.Headers;

namespace CaptureHub.Host.Auth;

/// <summary>Endpoint metadata: this state-changing endpoint needs the CSRF header and a matching Origin.</summary>
public sealed class CsrfRequiredMetadata
{
    public static readonly CsrfRequiredMetadata Instance = new();
}

public static class CsrfEndpointExtensions
{
    public static TBuilder RequireCsrf<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(CsrfRequiredMetadata.Instance);
}

/// <summary>
/// Enforces the double-submit CSRF header on unsafe methods of endpoints marked with <see cref="CsrfRequiredMetadata"/>,
/// and rejects a cross-origin Origin header when one is present (spec 06/08). It runs after authentication so the token
/// is checked against the signed-in owner, and before the endpoint so a forged request never reaches body parsing.
/// Token and form-field-free by design: only the header is accepted.
/// </summary>
public sealed class CsrfMiddleware(RequestDelegate next, IAntiforgery antiforgery, AppSettings settings)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // A bearer token is not an ambient credential a browser attaches on its own, so it is not subject to CSRF; the
        // operation access rules decide whether a token may call the operation at all.
        if (context.GetEndpoint()?.Metadata.GetMetadata<CsrfRequiredMetadata>() is null
            || IsSafeMethod(context.Request.Method)
            || (context.User.Identity?.IsAuthenticated == true && AuthConstants.CredentialOf(context.User) == CredentialKind.PersonalAccessToken))
        {
            await next(context);
            return;
        }

        if (context.Request.Headers.TryGetValue(HeaderNames.Origin, out var origin) && !IsPublicOrigin(origin.ToString()))
        {
            await Problems.Create(context, ProblemCodes.OriginNotAllowed).ExecuteAsync(context);
            return;
        }

        // Form posts are never valid here and parsing them for a token would let an anonymous caller trigger form parsing.
        if (context.Request.HasFormContentType)
        {
            await Problems.Create(context, ProblemCodes.CsrfInvalid).ExecuteAsync(context);
            return;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            await Problems.Create(context, ProblemCodes.CsrfInvalid).ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);

    private bool IsPublicOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin))
        {
            return false; // includes the literal "null" sent by sandboxed or cross-origin redirected contexts
        }

        var expected = settings.PublicOrigin;
        return string.Equals(origin.Scheme, expected.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(origin.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
            && origin.Port == expected.Port;
    }
}
