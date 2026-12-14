using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CaptureHub.Application.Api;
using CaptureHub.Application.Security;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace CaptureHub.Host.Auth;

/// <summary>
/// Authenticates <c>Authorization: Bearer ch_...</c> REST personal access tokens (spec 08). When any Authorization header is
/// present the request is authenticated by this handler alone: an invalid token is 401 and never falls back to a browser
/// cookie that happens to be on the request.
/// </summary>
public sealed class PatAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IApiTokenValidator tokens) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization.ToString(), out var header) ||
            !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(header.Parameter))
        {
            return AuthenticateResult.Fail("Not a bearer credential.");
        }

        var identity = await tokens.ValidateAsync(header.Parameter, Context.RequestAborted);
        if (identity is null)
        {
            return AuthenticateResult.Fail("Invalid token.");
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, identity.OwnerId.ToString()),
            new(AuthConstants.TokenIdClaim, identity.TokenId.ToString()),
        };
        claims.AddRange(identity.Scopes.Select(scope => new Claim(AuthConstants.ScopeClaim, scope)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, AuthConstants.PatScheme));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, AuthConstants.PatScheme));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer realm=\"capturehub\"";
        await Problems.Create(Context, ProblemCodes.InvalidToken).ExecuteAsync(Context);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        Problems.Create(Context, ProblemCodes.Forbidden).ExecuteAsync(Context);
}
