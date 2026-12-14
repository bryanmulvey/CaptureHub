using System.Security.Claims;
using CaptureHub.Application.Api;
using CaptureHub.Application.Security;
using CaptureHub.Host.Auth;
using CaptureHub.Host.Http;

namespace CaptureHub.Host.Api;

/// <summary>
/// Gives the request its owner and applies the contract's access rule for the matched operation, before the handler (and so
/// before any object lookup) runs:
/// <list type="bullet">
/// <item>the owner always comes from the authenticated principal, never from the route, query or body;</item>
/// <item>a personal access token on a cookie-only operation is 403 <c>credential_not_allowed</c>;</item>
/// <item>a token missing a required scope is 403 <c>insufficient_scope</c>, and the 403 says nothing about whether the target exists.</item>
/// </list>
/// A browser session has every owner scope. It runs after authentication and authorization, so an unauthenticated caller has
/// already been answered 401 and never reaches this point on a protected operation.
/// </summary>
public sealed class OperationAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, OwnerContext owner)
    {
        if (context.User.Identity is { IsAuthenticated: true } &&
            Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId))
        {
            owner.Set(ownerId);
        }

        var operation = context.GetEndpoint()?.Metadata.GetMetadata<OperationMetadata>()?.Operation;
        if (operation is null || operation.IsPublic)
        {
            await next(context);
            return;
        }

        var credential = AuthConstants.CredentialOf(context.User);
        var decision = OperationAccess.Evaluate(operation, credential, AuthConstants.ScopesOf(context.User));
        switch (decision)
        {
            case AccessDecision.Allowed:
                await next(context);
                return;
            case AccessDecision.CredentialNotAllowed:
                await Problems.Create(context, ProblemCodes.CredentialNotAllowed).ExecuteAsync(context);
                return;
            default:
                await Problems.Create(context, ProblemCodes.InsufficientScope).ExecuteAsync(context);
                return;
        }
    }
}
