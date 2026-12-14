# 04 | Logical data model and storage

## Conventions

UUID primary keys generated server-side except clientMutationId; PostgreSQL timestamptz UTC; strings UTF-8; all domain rows owner_id UUID NOT NULL. Use composite unique `(owner_id,id)` and composite FKs on user-owned relationships so cross-owner references are impossible. Identity user ID is UUID; owner deletion is an explicit administrative process, not cascading blindly. `created_at`, `updated_at` UTC; mutable API aggregates have bigint `version` starting 1, increment on changes. REST ETag is quoted decimal version; checklist/attachment/tag assignment mutations also increment parent note version. Note status active/archived/trash; completion independent. IDs not reused. Use check constraints for enums and lengths, EF mappings with migrations. Soft-delete notes; child rows retained until permanent purge; purge removes associations, files and reminder occurrences, not capture dedup ledger. No attachment public URLs.

```mermaid
erDiagram
  USER ||--o{ NOTE : owns
  USER ||--o{ TAG : owns
  TAG o|--o{ TAG : parent
  NOTE ||--o{ NOTE_TAG : has
  TAG ||--o{ NOTE_TAG : assigned
  NOTE ||--o{ CHECKLIST_ITEM : contains
  NOTE ||--o{ ATTACHMENT : contains
  NOTE ||--o{ REMINDER : schedules
  REMINDER ||--o{ OCCURRENCE : generates
  OCCURRENCE ||--o{ NOTIFICATION : produces
  USER ||--o{ RULE : defines
  USER ||--o{ PUSH_SUBSCRIPTION : registers
  USER ||--o{ WEBHOOK : configures
  USER ||--o{ CAPTURE_LEDGER : submits
  USER ||--o{ OUTBOX : owns
```

## Tables (logical fields beyond common columns)

| Entity | Fields, constraints, indexes |
|---|---|
| UserPreferences | owner_id PK, timezone IANA default UTC, theme system/light/dark, default_view list/board/grid/calendar/swipe, week_start monday/sunday, hide_completed boolean, font_scale enum normal/large, clock_format 12h/24h, updated_at, version. |
| Note | id, owner_id, type note/checklist, title nullable <=200, body <=100000 chars, original_text nullable <=100000, source web/share/api/mcp/import, status, completed bool, pinned bool, created_at, updated_at, trashed_at nullable, archived_at nullable, manual_rank bigint, version. Index owner/status/pinned/created_at/id, owner/status/manual_rank/id; generated search tsvector. Checklist titles required and unique case-insensitive among non-trash checklist notes per owner; restore collision yields conflict. |
| Tag | id, owner_id, name <=64, normalized_name (NFKC + invariant case fold), parent_id nullable, color hex RGB, sort_order int, version; unique sibling normalized names incl null parent via NULLS NOT DISTINCT; max depth 5, reject cycles; index owner/parent/order. Names may contain spaces; hashtag token only letters/digits/_/-. |
| NoteTag | owner_id, note_id, tag_id, created_at, origin manual/hashtag/rule; PK owner/note/tag; index owner/tag/note. |
| ChecklistItem | id, owner_id, note_id, text 1..1000, completed bool, position bigint, completed_at nullable, created_at, updated_at, version; index owner/note/position/id; note type checklist enforced by use case. |
| Attachment | id, owner_id, note_id, original_filename <=255, media_type <=128, size_bytes >0, sha256 64 hex, storage_key unique opaque, created_at; index owner/note/id. No executable interpretation. |
| Reminder | id, owner_id, note_id, label <=200, schedule_kind once/daily/weekly/monthly, timezone, local_start (timestamp without zone), interval int 1..365, weekdays smallint[] ISO 1..7, day_of_month nullable 1..31, next_due_at nullable, state active/paused/completed/cancelled, version, last_fired_at nullable; index active/next_due_at. One-time has interval=1, no weekdays/day_of_month; recurring fields conditional. |
| Occurrence | id, owner_id, reminder_id, due_at, status fired/skipped, created_at; UNIQUE(owner,reminder,due_at). |
| Notification | id, owner_id, occurrence_id, note_id, label snapshot, due_at, read_at nullable, created_at; unique owner/occurrence; index owner/read_at/created_at. |
| PushSubscription | id, owner_id, endpoint encrypted, endpoint_hash unique per owner, p256dh encrypted, auth encrypted, created_at, last_success_at, disabled_at; index owner/disabled_at. |
| Rule | id, owner_id, name, enabled, priority int, condition jsonb, action jsonb, version; index owner/enabled/priority/id. |
| ViewPreference | id, owner_id, view_type, config jsonb, version; unique owner/view_type; config includes visible tag IDs, board column order, grid sort. |
| CaptureLedger | owner_id, client_mutation_id UUID, fingerprint SHA256, result jsonb (minimal IDs and original outcome), created_at; PK owner/client_mutation_id; retained indefinitely until owner deletion. |
| IdempotencyRecord | owner_id, method, route_template + path target, key, fingerprint, response_status, response jsonb, created_at, expires_at; unique owner/method/route/key; do not store file bytes. |
| Webhook | id, owner_id, url, encrypted_secret, event_types array, enabled, version, created_at; never return secret except create/rotate. |
| Outbox | id, owner_id, event_type, aggregate_id, payload jsonb minimal metadata, destination_kind, destination_id, attempts, next_attempt_at, lease_until, status pending/sent/dead, last_error_code, created_at; unique event+destination via delivery_key. |
| ApiToken | id, owner_id, name, prefix, hash, scopes array, created_at, expires_at, last_used_at, revoked_at; no raw token stored. |
| AuditEvent | id, owner_id nullable, actor_kind, actor_id nullable, action, target_type/id, outcome, correlation_id, created_at; no note text, credentials or private URLs. |
| TransferJob | id, owner_id, kind export/import, state queued/running/succeeded/failed, options jsonb, staging_key nullable, result_key nullable, safe_error nullable, created_at, updated_at, expires_at; index owner/state. |

OAuth/Identity tables managed by libraries; Hangfire schema separate; do not include auth secrets in portable export. Config encryption key ring persisted separate from DB. Search uses tsvector over title, body, original_text and a derived search_items text field from checklist items; update search_items in same transaction on item mutation; GIN index; tags searched via join and exact filter. Use `simple` text config for mixed technical vocabulary. Add index for due reminders and outbox ready state. File bytes on private volume, relative random path (e.g. `blobs/ab/<uuid>`); ignore client path. Max 25 MiB each, 10 per note, 50 MiB request, 10 GiB per owner default; enforce atomic quota with owner advisory lock. File name display only.

## Lifecycle

Trash excludes from all default queries; restore returns active/unpinned if prior pin was cleared on trash; archive excludes inbox, includes explicit archive search; both cancel active reminder schedules by setting paused; restore does not automatically resume. Trashed data retained 30 days then purge; manual permanent purge only for trash. Tag deletion removes associations, reparents children to parent only if no sibling collisions, otherwise 409; disable rules referring to deleted tags/lists with visible explanation. Checklist item changes are atomic with note version. No hard delete of active notes via API.
