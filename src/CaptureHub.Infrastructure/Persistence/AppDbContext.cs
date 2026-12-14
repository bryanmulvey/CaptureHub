using CaptureHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>
/// The single EF Core context (Identity tables + domain tables, one database, one migration chain).
/// Table and column names are snake_case via EFCore.NamingConventions.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<OwnerUser, IdentityRole<Guid>, Guid>(options)
{
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DbSet<OwnerSession> OwnerSessions => Set<OwnerSession>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfiguration(new OwnerSessionConfiguration());
    }
}
