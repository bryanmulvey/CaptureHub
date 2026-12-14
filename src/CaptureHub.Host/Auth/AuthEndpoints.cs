using System.Globalization;
using System.Security.Claims;
using CaptureHub.Application.Auth;
using CaptureHub.Host.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace CaptureHub.Host.Auth;

/// <summary>Request and response shapes of the auth operations (contracts/openapi.yaml: Csrf, Login, Session, PasswordChange).</summary>
public sealed record CsrfResponse(string CsrfToken);

public sealed record LoginRequest
{
    public required string Username { get; init; }

    public required string Password { get; init; }
}

public sealed record SessionResponse(Guid OwnerId, string Username, string CsrfToken);

public sealed record PasswordChangeRequest
{
    public required string CurrentPassword { get; init; }

    public required string NewPassword { get; init; }
}

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");

        group.MapGet("/csrf", GetCsrf).WithName("getCsrf").AllowAnonymous();
        group.MapPost("/login", Login).WithName("login").AllowAnonymous().RequireCsrf().RequireRateLimiting(AuthConstants.LoginRateLimitPolicy);
        group.MapGet("/session", GetSession).WithName("getSession");
        group.MapPost("/logout", Logout).WithName("logout").RequireCsrf();
        group.MapPost("/password", ChangePassword).WithName("changePassword").RequireCsrf();
        return app;
    }

    private static IResult GetCsrf(HttpContext context, IAntiforgery antiforgery) =>
        Results.Json(new CsrfResponse(NewToken(context, antiforgery)));

    private static async Task<IResult> Login(LoginRequest request, HttpContext context, IAuthService auth, IAntiforgery antiforgery)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Username.Length is 0 or > UsernameRules.LoginMaxLength)
        {
            errors["username"] = [$"Enter a username of 1 to {UsernameRules.LoginMaxLength} characters."];
        }

        if (request.Password.Length == 0 || PasswordPolicy.CountCharacters(request.Password) > PasswordPolicy.MaxLength)
        {
            errors["password"] = [$"Enter a password of 1 to {PasswordPolicy.MaxLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Problems.Create(context, StatusCodes.Status422UnprocessableEntity, "validation_failed", "Request validation failed", errors: errors);
        }

        var previousSession = SessionIdOf(context.User);
        var result = await auth.LoginAsync(request.Username, request.Password, context.RequestAborted);
        switch (result.Status)
        {
            case LoginStatus.Succeeded:
                // A new session replaces any session this browser already had (rotation after login).
                if (previousSession is { } previous)
                {
                    await auth.LogoutAsync(previous, context.RequestAborted);
                }

                var principal = AuthSetup.CreatePrincipal(result.Session!);
                await context.SignInAsync(AuthConstants.CookieScheme, principal, new AuthenticationProperties { IsPersistent = true, AllowRefresh = false });
                context.User = principal; // the CSRF token handed back is bound to the new identity
                return Results.Json(new SessionResponse(result.Session!.OwnerId, result.Session.Username, NewToken(context, antiforgery)));

            case LoginStatus.Throttled:
                return Throttled(context, result.RetryAfter);

            default:
                // One message for unknown user and wrong password alike.
                return Problems.Create(context, StatusCodes.Status401Unauthorized, "invalid_credentials", "Invalid username or password");
        }
    }

    private static IResult GetSession(HttpContext context, IAntiforgery antiforgery)
    {
        var owner = OwnerIdOf(context.User);
        var name = context.User.FindFirstValue(ClaimTypes.Name);
        if (owner is null || name is null)
        {
            return Problems.Create(context, StatusCodes.Status401Unauthorized, "unauthenticated", "Authentication required");
        }

        return Results.Json(new SessionResponse(owner.Value, name, NewToken(context, antiforgery)));
    }

    private static async Task<IResult> Logout(HttpContext context, IAuthService auth)
    {
        if (SessionIdOf(context.User) is { } session)
        {
            await auth.LogoutAsync(session, context.RequestAborted);
        }

        await context.SignOutAsync(AuthConstants.CookieScheme);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangePassword(PasswordChangeRequest request, HttpContext context, IAuthService auth)
    {
        // The owner is always the signed-in owner; nothing in the body can name another.
        if (OwnerIdOf(context.User) is not { } ownerId)
        {
            return Problems.Create(context, StatusCodes.Status401Unauthorized, "unauthenticated", "Authentication required");
        }

        var errors = new Dictionary<string, string[]>();
        if (request.CurrentPassword.Length == 0 || PasswordPolicy.CountCharacters(request.CurrentPassword) > PasswordPolicy.MaxLength)
        {
            errors["currentPassword"] = [$"Enter your current password (up to {PasswordPolicy.MaxLength} characters)."];
        }

        if (request.NewPassword.Length > PasswordPolicy.MaxLength * 2 || PasswordPolicy.CountCharacters(request.NewPassword) is < PasswordPolicy.MinLength or > PasswordPolicy.MaxLength)
        {
            errors["newPassword"] = [$"Use {PasswordPolicy.MinLength} to {PasswordPolicy.MaxLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Problems.Create(context, StatusCodes.Status422UnprocessableEntity, "validation_failed", "Request validation failed", errors: errors);
        }

        var result = await auth.ChangePasswordAsync(ownerId, request.CurrentPassword, request.NewPassword, context.RequestAborted);
        switch (result.Status)
        {
            case PasswordChangeStatus.Changed:
                // Every session of this owner was revoked, including this one: sign in again with the new password.
                await context.SignOutAsync(AuthConstants.CookieScheme);
                return Results.NoContent();

            case PasswordChangeStatus.InvalidCurrentPassword:
                return Problems.Create(
                    context,
                    StatusCodes.Status422UnprocessableEntity,
                    "invalid_current_password",
                    "The current password is incorrect",
                    errors: new Dictionary<string, string[]> { ["currentPassword"] = ["The current password is incorrect."] });

            case PasswordChangeStatus.PolicyViolation:
                var messages = (result.Violations ?? []).Select(PasswordPolicy.Describe).DefaultIfEmpty("The password is not acceptable.").ToArray();
                return Problems.Create(
                    context,
                    StatusCodes.Status422UnprocessableEntity,
                    "password_policy",
                    "The new password is not acceptable",
                    errors: new Dictionary<string, string[]> { ["newPassword"] = messages });

            default:
                return Throttled(context, result.RetryAfter);
        }
    }

    private static IResult Throttled(HttpContext context, TimeSpan? retryAfter)
    {
        var seconds = (int)Math.Max(1, Math.Ceiling((retryAfter ?? TimeSpan.FromMinutes(1)).TotalSeconds));
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Problems.Create(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", "Too many attempts. Try again later.");
    }

    private static string NewToken(HttpContext context, IAntiforgery antiforgery) =>
        antiforgery.GetAndStoreTokens(context).RequestToken ?? throw new InvalidOperationException("Antiforgery produced no token.");

    private static Guid? OwnerIdOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static Guid? SessionIdOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AuthConstants.SessionIdClaim), out var id) ? id : null;
}
