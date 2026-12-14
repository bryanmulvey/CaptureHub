using System.Linq.Expressions;
using CaptureHub.Application.Security;
using CaptureHub.Domain;
using CaptureHub.Domain.Notes;
using CaptureHub.Domain.Preferences;
using CaptureHub.Domain.Security;
using CaptureHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>
/// The single EF Core context (Identity tables + domain tables, one database, one migration chain).
/// Table and column names are snake_case via EFCore.NamingConventions.
/// Owned rows carry a global query filter on the current owner as a backstop behind the explicit owner predicates that
/// every use case writes. With no owner set the filter matches nothing (fail closed). Code that must look across owners
/// (authentication, operator CLI, retention jobs) says so with IgnoreQueryFilters() and applies its own predicate.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IOwnerContext? ownerContext = null)
    : IdentityDbContext<OwnerUser, IdentityRole<Guid>, Guid>(options)
{
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DbSet<OwnerSession> OwnerSessions => Set<OwnerSession>();

    public DbSet<UserPreferences> Preferences => Set<UserPreferences>();

    public DbSet<Note> Notes => Set<Note>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<NoteTag> NoteTags => Set<NoteTag>();

    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<CaptureLedgerEntry> CaptureLedger => Set<CaptureLedgerEntry>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    /// <summary>Read by the query filters on every query. Guid.Empty belongs to no owner, so no row matches.</summary>
    private Guid CurrentOwnerId => ownerContext is { HasOwner: true } ? ownerContext.OwnerId : Guid.Empty;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfiguration(new OwnerSessionConfiguration());
        OwnedModelConfiguration.Apply(builder);

        foreach (var entityType in builder.Model.GetEntityTypes().Where(e => typeof(IOwnedEntity).IsAssignableFrom(e.ClrType) || e.ClrType == typeof(AuditEvent)))
        {
            builder.Entity(entityType.ClrType).HasQueryFilter(OwnerFilter(entityType.ClrType));
        }
    }

    private LambdaExpression OwnerFilter(Type entityType)
    {
        var entity = Expression.Parameter(entityType, "e");
        var owner = Expression.Convert(Expression.Property(entity, "OwnerId"), typeof(Guid?));
        var current = Expression.Convert(Expression.Property(Expression.Constant(this), nameof(CurrentOwnerId)), typeof(Guid?));
        return Expression.Lambda(Expression.Equal(owner, current), entity);
    }
}
