using CaptureHub.Domain.Notes;
using CaptureHub.Domain.Preferences;
using CaptureHub.Domain.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>
/// Schema conventions for owner-scoped data (spec 04). Every owned table has `owner_id` NOT NULL referencing the owner,
/// parents expose a composite unique `(owner_id, id)`, and every relationship between owned rows is a composite foreign
/// key on `(owner_id, parent_id)`, so a row can never point at another owner's row even if application code is wrong.
/// </summary>
internal static class OwnedModelConfiguration
{
    internal static string In(string column, IEnumerable<string> values) =>
        $"\"{column}\" IN ({string.Join(", ", values.Select(v => "'" + v + "'"))})";

    private static void OwnerReference<T>(EntityTypeBuilder<T> builder) where T : class =>
        builder.HasOne<OwnerUser>().WithMany().HasForeignKey("OwnerId").OnDelete(DeleteBehavior.Restrict).IsRequired();

    public static void Apply(ModelBuilder model)
    {
        model.Entity<UserPreferences>(b =>
        {
            b.ToTable("user_preferences", t =>
            {
                t.HasCheckConstraint("ck_user_preferences_theme", In("theme", PreferenceValues.Themes));
                t.HasCheckConstraint("ck_user_preferences_default_view", In("default_view", PreferenceValues.DefaultViews));
                t.HasCheckConstraint("ck_user_preferences_week_start", In("week_start", PreferenceValues.WeekStarts));
                t.HasCheckConstraint("ck_user_preferences_font_scale", In("font_scale", PreferenceValues.FontScales));
                t.HasCheckConstraint("ck_user_preferences_clock_format", In("clock_format", PreferenceValues.ClockFormats));
                t.HasCheckConstraint("ck_user_preferences_version", "\"version\" >= 1");
            });
            b.HasKey(p => p.OwnerId);
            b.Property(p => p.Timezone).HasMaxLength(64);
            b.Property(p => p.Version).IsConcurrencyToken();
            OwnerReference(b);
        });

        model.Entity<Note>(b =>
        {
            b.ToTable("notes", t =>
            {
                t.HasCheckConstraint("ck_notes_type", In("type", NoteType.All));
                t.HasCheckConstraint("ck_notes_status", In("status", NoteStatus.All));
                t.HasCheckConstraint("ck_notes_source", In("source", NoteSource.All));
                t.HasCheckConstraint("ck_notes_version", "\"version\" >= 1");
            });
            b.HasKey(n => n.Id);
            b.HasAlternateKey(n => new { n.OwnerId, n.Id }); // target of every composite foreign key below
            b.Property(n => n.Title).HasMaxLength(NoteLimits.TitleMaxLength);
            b.Property(n => n.Body).HasMaxLength(NoteLimits.BodyMaxLength);
            b.Property(n => n.OriginalText).HasMaxLength(NoteLimits.BodyMaxLength);
            b.Property(n => n.Version).IsConcurrencyToken();
            b.HasIndex(n => new { n.OwnerId, n.Status, n.Pinned, n.CreatedAt, n.Id }).HasDatabaseName("ix_notes_owner_status_pinned_created");
            b.HasIndex(n => new { n.OwnerId, n.Status, n.ManualRank, n.Id }).HasDatabaseName("ix_notes_owner_status_rank");
            OwnerReference(b);
        });

        model.Entity<Tag>(b =>
        {
            b.ToTable("tags", t =>
            {
                t.HasCheckConstraint("ck_tags_color", "\"color\" ~ '^#[0-9a-fA-F]{6}$'");
                t.HasCheckConstraint("ck_tags_name_length", "char_length(\"name\") BETWEEN 1 AND " + NoteLimits.TagNameMaxLength);
                t.HasCheckConstraint("ck_tags_version", "\"version\" >= 1");
            });
            b.HasKey(t => t.Id);
            b.HasAlternateKey(t => new { t.OwnerId, t.Id });
            b.Property(t => t.Name).HasMaxLength(NoteLimits.TagNameMaxLength);
            b.Property(t => t.NormalizedName).HasMaxLength(NoteLimits.TagNameMaxLength * 2);
            b.Property(t => t.Color).HasMaxLength(7);
            b.Property(t => t.Version).IsConcurrencyToken();
            // Siblings are unique on the normalized name, including root tags (a null parent counts as one value).
            b.HasIndex(t => new { t.OwnerId, t.ParentId, t.NormalizedName }).IsUnique().AreNullsDistinct(false).HasDatabaseName("ux_tags_owner_parent_name");
            b.HasIndex(t => new { t.OwnerId, t.ParentId, t.SortOrder }).HasDatabaseName("ix_tags_owner_parent_order");
            b.HasOne<Tag>().WithMany().HasForeignKey(t => new { t.OwnerId, t.ParentId }).HasPrincipalKey(t => new { t.OwnerId, t.Id })
                .OnDelete(DeleteBehavior.Restrict).IsRequired(false); // the use case re-parents children before deleting
            OwnerReference(b);
        });

        model.Entity<NoteTag>(b =>
        {
            b.ToTable("note_tags", t => t.HasCheckConstraint("ck_note_tags_origin", In("origin", NoteTagOrigin.All)));
            b.HasKey(nt => new { nt.OwnerId, nt.NoteId, nt.TagId });
            b.HasIndex(nt => new { nt.OwnerId, nt.TagId, nt.NoteId }).HasDatabaseName("ix_note_tags_owner_tag_note");
            b.HasOne<Note>().WithMany().HasForeignKey(nt => new { nt.OwnerId, nt.NoteId }).HasPrincipalKey(n => new { n.OwnerId, n.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Tag>().WithMany().HasForeignKey(nt => new { nt.OwnerId, nt.TagId }).HasPrincipalKey(t => new { t.OwnerId, t.Id }).OnDelete(DeleteBehavior.Cascade);
            OwnerReference(b);
        });

        model.Entity<ChecklistItem>(b =>
        {
            b.ToTable("checklist_items", t =>
            {
                t.HasCheckConstraint("ck_checklist_items_text_length", "char_length(\"text\") BETWEEN 1 AND " + NoteLimits.ChecklistItemTextMaxLength);
                t.HasCheckConstraint("ck_checklist_items_version", "\"version\" >= 1");
            });
            b.HasKey(i => i.Id);
            b.HasAlternateKey(i => new { i.OwnerId, i.Id });
            b.Property(i => i.Text).HasMaxLength(NoteLimits.ChecklistItemTextMaxLength);
            b.Property(i => i.Version).IsConcurrencyToken();
            b.HasIndex(i => new { i.OwnerId, i.NoteId, i.Position, i.Id }).HasDatabaseName("ix_checklist_items_owner_note_position");
            b.HasOne<Note>().WithMany().HasForeignKey(i => new { i.OwnerId, i.NoteId }).HasPrincipalKey(n => new { n.OwnerId, n.Id }).OnDelete(DeleteBehavior.Cascade);
            OwnerReference(b);
        });

        model.Entity<Attachment>(b =>
        {
            b.ToTable("attachments", t =>
            {
                t.HasCheckConstraint("ck_attachments_size", "\"size_bytes\" > 0");
                t.HasCheckConstraint("ck_attachments_sha256", "\"sha256\" ~ '^[0-9a-f]{64}$'");
            });
            b.HasKey(a => a.Id);
            b.HasAlternateKey(a => new { a.OwnerId, a.Id });
            b.Property(a => a.OriginalFilename).HasMaxLength(NoteLimits.FilenameMaxLength);
            b.Property(a => a.MediaType).HasMaxLength(NoteLimits.MediaTypeMaxLength);
            b.Property(a => a.Sha256).HasMaxLength(64);
            b.Property(a => a.StorageKey).HasMaxLength(128);
            b.HasIndex(a => a.StorageKey).IsUnique().HasDatabaseName("ux_attachments_storage_key");
            b.HasIndex(a => new { a.OwnerId, a.NoteId, a.Id }).HasDatabaseName("ix_attachments_owner_note");
            b.HasOne<Note>().WithMany().HasForeignKey(a => new { a.OwnerId, a.NoteId }).HasPrincipalKey(n => new { n.OwnerId, n.Id }).OnDelete(DeleteBehavior.Cascade);
            OwnerReference(b);
        });

        model.Entity<CaptureLedgerEntry>(b =>
        {
            b.ToTable("capture_ledger", t => t.HasCheckConstraint("ck_capture_ledger_fingerprint", "\"fingerprint\" ~ '^[0-9a-f]{64}$'"));
            b.HasKey(e => new { e.OwnerId, e.ClientMutationId });
            b.Property(e => e.Fingerprint).HasMaxLength(64);
            b.Property(e => e.Result).HasColumnType("jsonb");
            OwnerReference(b);
        });

        model.Entity<IdempotencyRecord>(b =>
        {
            b.ToTable("idempotency_records", t => t.HasCheckConstraint("ck_idempotency_records_fingerprint", "\"fingerprint\" ~ '^[0-9a-f]{64}$'"));
            b.HasKey(r => new { r.OwnerId, r.Method, r.Route, r.Key });
            b.Property(r => r.Method).HasMaxLength(10);
            b.Property(r => r.Route).HasMaxLength(512);
            b.Property(r => r.Key).HasMaxLength(128);
            b.Property(r => r.Fingerprint).HasMaxLength(64);
            // Plain text, not jsonb: a replay must return the original bytes (jsonb reorders keys and rewrites whitespace),
            // and a 204 response has an empty body, which is not JSON at all.
            b.Property(r => r.Response).HasColumnType("text");
            b.HasIndex(r => r.ExpiresAt).HasDatabaseName("ix_idempotency_records_expires");
            OwnerReference(b);
        });

        model.Entity<ApiToken>(b =>
        {
            b.ToTable("api_tokens", t => t.HasCheckConstraint("ck_api_tokens_hash_length", "octet_length(\"hash\") = 32"));
            b.HasKey(a => a.Id);
            b.HasAlternateKey(a => new { a.OwnerId, a.Id });
            b.Property(a => a.Name).HasMaxLength(100);
            b.Property(a => a.Prefix).HasMaxLength(16);
            b.HasIndex(a => a.Prefix).IsUnique().HasDatabaseName("ux_api_tokens_prefix");
            b.HasIndex(a => a.OwnerId).HasDatabaseName("ix_api_tokens_owner");
            OwnerReference(b);
        });

        model.Entity<AuditEvent>(b =>
        {
            b.ToTable("audit_events");
            b.HasKey(e => e.Id);
            b.Property(e => e.ActorKind).HasMaxLength(32);
            b.Property(e => e.Action).HasMaxLength(64);
            b.Property(e => e.TargetType).HasMaxLength(32);
            b.Property(e => e.Outcome).HasMaxLength(32);
            b.Property(e => e.CorrelationId).HasMaxLength(64);
            b.HasIndex(e => new { e.OwnerId, e.CreatedAt }).HasDatabaseName("ix_audit_events_owner_created");
            b.HasOne<OwnerUser>().WithMany().HasForeignKey(e => e.OwnerId).OnDelete(DeleteBehavior.Restrict).IsRequired(false);
        });
    }
}
