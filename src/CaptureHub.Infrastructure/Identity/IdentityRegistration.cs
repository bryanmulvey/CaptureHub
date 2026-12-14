using CaptureHub.Application.Api;
using CaptureHub.Application.Auditing;
using CaptureHub.Application.Auth;
using CaptureHub.Application.Security;
using CaptureHub.Infrastructure.Persistence;
using CaptureHub.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NodaTime;

namespace CaptureHub.Infrastructure.Identity;

public static class IdentityRegistration
{
    /// <summary>PBKDF2-HMAC-SHA512 iterations for new password hashes (ASP.NET Core Identity format V3).</summary>
    public const int PasswordHashIterations = 600_000;

    public static IServiceCollection AddOwnerIdentity(this IServiceCollection services)
    {
        services.AddOptions<AuthOptions>();
        services.TryAddScoped<OwnerContext>();
        services.TryAddScoped<IOwnerContext>(sp => sp.GetRequiredService<OwnerContext>());

        services.AddIdentityCore<OwnerUser>(options =>
            {
                // Length is the only composition rule (spec 08); Application.PasswordPolicy states it too.
                options.Password.RequiredLength = PasswordPolicy.MinLength;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;
                options.User.RequireUniqueEmail = false;
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<AppDbContext>();

        // Lockout limits follow AuthOptions so the persistent and in-memory layers agree.
        services.AddOptions<IdentityOptions>().Configure<IOptions<AuthOptions>>((identity, auth) =>
        {
            identity.Lockout.MaxFailedAccessAttempts = auth.Value.MaxFailedAttempts;
            identity.Lockout.DefaultLockoutTimeSpan = auth.Value.LockoutDuration;
        });

        services.Configure<PasswordHasherOptions>(options =>
        {
            options.CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3;
            options.IterationCount = PasswordHashIterations;
        });

        services.TryAddSingleton(sp =>
        {
            var auth = sp.GetRequiredService<IOptions<AuthOptions>>().Value;
            return new LoginThrottle(sp.GetRequiredService<IClock>(), auth.MaxFailedAttempts, Duration.FromTimeSpan(auth.LockoutDuration));
        });
        services.TryAddSingleton<DummyPasswordHash>();
        services.TryAddScoped<ICorrelationContext>(sp => sp.GetRequiredService<CorrelationContext>());
        services.TryAddScoped<CorrelationContext>();
        services.TryAddScoped<IAuditLog, DbAuditLog>();
        services.TryAddScoped<IApiTokenValidator, ApiTokenValidator>();
        services.TryAddScoped<IIdempotencyStore, IdempotencyStore>();
        services.TryAddScoped<AuthService>();
        services.TryAddScoped<IAuthService>(sp => sp.GetRequiredService<AuthService>());
        services.TryAddScoped<IOwnerProvisioning, OwnerProvisioning>();
        return services;
    }
}
