using Microsoft.AspNetCore.Identity;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>ASP.NET Core Identity user. The Identity user ID is the owner ID used by every domain row.</summary>
public sealed class OwnerUser : IdentityUser<Guid>;
