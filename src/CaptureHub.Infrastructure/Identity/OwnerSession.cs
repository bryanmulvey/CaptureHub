using CaptureHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NodaTime;

namespace CaptureHub.Infrastructure.Identity;

/// <summary>
/// Server-side record of one browser login. The cookie only references it, so logout, password change and
/// operator reset can revoke access immediately without waiting for a cookie to expire.
/// </summary>
public sealed class OwnerSession
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant LastSeenAt { get; set; }

    /// <summary>Sliding deadline, never later than <see cref="AbsoluteExpiresAt"/>.</summary>
    public Instant IdleExpiresAt { get; set; }

    public Instant AbsoluteExpiresAt { get; set; }

    public Instant? RevokedAt { get; set; }
}

internal sealed class OwnerSessionConfiguration : IEntityTypeConfiguration<OwnerSession>
{
    public void Configure(EntityTypeBuilder<OwnerSession> builder)
    {
        builder.ToTable("owner_sessions");
        builder.HasKey(s => s.Id);
        builder.HasOne<OwnerUser>().WithMany().HasForeignKey(s => s.OwnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => s.OwnerId);
    }
}
