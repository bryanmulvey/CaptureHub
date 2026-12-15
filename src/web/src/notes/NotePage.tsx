import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { Link, useBlocker, useNavigate, useParams } from 'react-router';
import { useAuth } from '../auth/AuthProvider';
import { TagPicker } from '../tags/TagPicker';
import { TAGS_KEY } from '../tags/TagsProvider';
import { ConfirmPanel } from './ConfirmPanel';
import { describeFailure, formatInstant } from './format';
import { MarkdownPreview } from './MarkdownPreview';
import { useNotesClient } from './NotesProvider';
import type { Note, NoteFailure, NotePatch } from './notesClient';

/** `/notes/new` and `/notes/:id`. */
export function NotePage() {
  const { id } = useParams();
  const notes = useNotesClient();
  const auth = useAuth();
  const query = useQuery({
    queryKey: ['note', id],
    enabled: id !== undefined && id !== 'new',
    // A note is only ever shown from a fresh read. A remembered copy would show a status and version that another page or
    // device has since changed, and saving from it would raise a false conflict.
    gcTime: 0,
    queryFn: async () => {
      const result = await notes.get(id ?? '');
      if (!result.ok) throw new LoadFailure(result.failure);
      return result.value;
    },
  });

  const failure = query.error instanceof LoadFailure ? query.error.failure : query.isError ? ({ kind: 'network' } as const) : null;
  const sessionEnded = failure?.kind === 'unauthenticated';
  useEffect(() => {
    if (sessionEnded) auth.expire();
  }, [sessionEnded, auth]);

  if (id === 'new') return <NoteEditor note={null} />;
  if (failure?.kind === 'not_found') {
    return (
      <>
        <h1>Note not found</h1>
        <p>This note does not exist, or it was deleted.</p>
        <Link to="/inbox">Back to your inbox</Link>
      </>
    );
  }
  if (failure) {
    return (
      <p role="alert">
        {describeFailure(failure, 'open the note')}{' '}
        <button type="button" onClick={() => void query.refetch()}>
          Try again
        </button>
      </p>
    );
  }
  if (query.data === undefined) return <p role="status">Loading note…</p>;
  // Re-keyed when a different note (or a fresh copy after a reload) arrives, so the drafts start from what the server has.
  return <NoteEditor key={query.data.id} note={query.data} />;
}

class LoadFailure extends Error {
  constructor(readonly failure: NoteFailure) {
    super(failure.kind);
  }
}

const idsOf = (note: Note | null): string[] => note?.tags.map((tag) => tag.id) ?? [];

/** Tags are a set: the order they were ticked in does not matter. */
const sameTags = (a: readonly string[], b: readonly string[]): boolean => a.length === b.length && a.every((id) => b.includes(id));

interface Conflict {
  /** The note as it is on the server now. */
  server: Note;
}

function NoteEditor({ note: initial }: { note: Note | null }) {
  const notes = useNotesClient();
  const auth = useAuth();
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  // The last copy known to match the server. Every successful save or action replaces it.
  const [base, setBase] = useState<Note | null>(initial);
  const [title, setTitle] = useState(initial?.title ?? '');
  const [body, setBody] = useState(initial?.body ?? '');
  const [tagIds, setTagIds] = useState<string[]>(() => idsOf(initial));
  const [preview, setPreview] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [fieldErrors, setFieldErrors] = useState<Record<string, string[]>>({});
  const [conflict, setConflict] = useState<Conflict | null>(null);
  const [confirmingPurge, setConfirmingPurge] = useState(false);
  const conflictHeading = useRef<HTMLHeadingElement>(null);
  // Set just before a deliberate navigation (after creating or deleting) so the unsaved-changes guard lets it through.
  const leaving = useRef(false);
  const purgeButton = useRef<HTMLButtonElement>(null);
  // A retry of the same unsaved new note reuses its key, so a lost response cannot create two notes (spec 06).
  const attempt = useRef<{ fingerprint: string; key: string } | null>(null);

  const readOnly = base?.status === 'trash';
  const dirty = title !== (base?.title ?? '') || body !== (base?.body ?? '') || !sameTags(tagIds, idsOf(base));
  const blocker = useBlocker(() => dirty && !busy && !leaving.current);

  useEffect(() => {
    if (conflict) conflictHeading.current?.focus();
  }, [conflict]);

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => {
      event.preventDefault();
    };
    window.addEventListener('beforeunload', warn);
    return () => {
      window.removeEventListener('beforeunload', warn);
    };
  }, [dirty]);

  function handleFailure(failure: NoteFailure, action: string) {
    if (failure.kind === 'unauthenticated') auth.expire();
    if (failure.kind === 'validation') {
      setFieldErrors(failure.fieldErrors);
      // A tag that no longer exists is the usual cause: reload the list so the picker stops offering it.
      if (failure.fieldErrors.tagIds) void queryClient.invalidateQueries({ queryKey: TAGS_KEY });
    }
    setMessage(describeFailure(failure, action));
  }

  async function reloadFromServer(): Promise<Note | null> {
    if (!base) return null;
    const result = await notes.get(base.id);
    if (!result.ok) {
      handleFailure(result.failure, 'reload the note');
      return null;
    }
    return result.value;
  }

  async function save() {
    if (busy || readOnly || !dirty) return;
    setBusy(true);
    setMessage('');
    setFieldErrors({});
    const trimmed = title.trim();

    if (base === null) {
      const fingerprint = JSON.stringify([title, body, [...tagIds].sort()]);
      if (attempt.current?.fingerprint !== fingerprint) attempt.current = { fingerprint, key: crypto.randomUUID() };
      const input = { title: trimmed === '' ? null : trimmed, body, ...(tagIds.length > 0 ? { tagIds } : {}) };
      const result = await notes.create(input, attempt.current.key);
      setBusy(false);
      if (!result.ok) {
        handleFailure(result.failure, 'save the note');
        return;
      }
      await queryClient.invalidateQueries({ queryKey: ['notes'] });
      leaving.current = true; // everything is saved, so the unsaved-changes guard must let this navigation through
      void navigate(`/notes/${result.value.id}`, { replace: true });
      return;
    }

    // Send only what this editor changed, so a field someone else edited meanwhile is not overwritten by accident.
    const patch: NotePatch = {};
    if (title !== (base.title ?? '')) patch.title = trimmed === '' ? null : trimmed;
    if (body !== base.body) patch.body = body;
    if (!sameTags(tagIds, idsOf(base))) patch.tagIds = tagIds;
    const result = await notes.update(base.id, patch, base.version);
    setBusy(false);
    if (!result.ok) {
      if (result.failure.kind === 'stale') {
        const server = await reloadFromServer();
        if (server) {
          setConflict({ server });
          setMessage('This note was changed somewhere else. Your changes are not saved yet. Choose which version to keep.');
        }
        return;
      }
      handleFailure(result.failure, 'save the note');
      return;
    }
    adopt(result.value, 'Saved.', true);
  }

  /** Makes a server copy the new baseline. Unsaved text is kept unless `resetDraft` says the draft should follow the server. */
  function adopt(next: Note, announcement: string, resetDraft = false) {
    const draftWasClean = !dirty;
    setBase(next);
    if (resetDraft || draftWasClean) {
      setTitle(next.title ?? '');
      setBody(next.body);
      setTagIds(idsOf(next));
    }
    setConflict(null);
    setMessage(announcement);
    void queryClient.invalidateQueries({ queryKey: ['notes'] });
    queryClient.setQueryData(['note', next.id], next);
  }

  async function keepMine() {
    if (!conflict || !base) return;
    setBusy(true);
    const trimmed = title.trim();
    const mine: NotePatch = { title: trimmed === '' ? null : trimmed, body };
    if (!sameTags(tagIds, idsOf(base))) mine.tagIds = tagIds;
    const result = await notes.update(base.id, mine, conflict.server.version);
    setBusy(false);
    if (!result.ok) {
      if (result.failure.kind === 'stale') {
        const server = await reloadFromServer();
        if (server) setConflict({ server }); // it moved again: show the newest, never overwrite blindly
        return;
      }
      handleFailure(result.failure, 'save your version');
      return;
    }
    adopt(result.value, 'Saved your version over the other change.', true);
  }

  function useSaved() {
    if (!conflict) return;
    adopt(conflict.server, 'Your unsaved changes were discarded. Showing the saved version.', true);
  }

  async function lifecycle(action: 'archive' | 'trash' | 'restore' | 'pin' | 'unpin') {
    if (!base || busy) return;
    setBusy(true);
    setMessage('');
    const label = { archive: 'archive the note', trash: 'move the note to the trash', restore: 'restore the note', pin: 'pin the note', unpin: 'unpin the note' }[action];
    const result =
      action === 'pin' || action === 'unpin'
        ? await notes.update(base.id, { pinned: action === 'pin' }, base.version)
        : await notes[action](base.id, base.version);
    setBusy(false);
    if (!result.ok) {
      if (result.failure.kind === 'stale') {
        const server = await reloadFromServer();
        if (server) {
          setBase(server);
          setMessage('This note was changed somewhere else, so nothing was done. Review it and try again.');
        }
        return;
      }
      handleFailure(result.failure, label);
      return;
    }
    adopt(result.value, { archive: 'Note archived.', trash: 'Note moved to the trash.', restore: 'Note restored.', pin: 'Note pinned.', unpin: 'Note unpinned.' }[action]);
  }

  async function purge() {
    if (!base) return;
    setBusy(true);
    const result = await notes.purge(base.id, base.version);
    setBusy(false);
    if (!result.ok) {
      setConfirmingPurge(false);
      handleFailure(result.failure, 'delete the note');
      return;
    }
    leaving.current = true; // the note is gone; there is nothing left to protect
    queryClient.removeQueries({ queryKey: ['note', base.id] });
    await queryClient.invalidateQueries({ queryKey: ['notes'] });
    void navigate('/trash', { replace: true });
  }

  function onKeyDown(event: React.KeyboardEvent) {
    if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) {
      event.preventDefault();
      void save();
    }
  }

  const heading = base === null ? 'New note' : (base.title ?? 'Untitled note');

  return (
    <>
      <p>
        <Link to={base?.status === 'trash' ? '/trash' : base?.status === 'archived' ? '/archive' : '/inbox'}>Back to the list</Link>
      </p>
      <h1>{heading}</h1>
      <p role="status" aria-live="polite" className="status-line">
        {message}
      </p>

      {blocker.state === 'blocked' && (
        <div role="alertdialog" aria-labelledby="leave-title" className="confirm-panel">
          <h2 id="leave-title">Leave without saving?</h2>
          <p>You have changes that are not saved.</p>
          <div className="actions">
            <button type="button" onClick={() => {
                blocker.reset();
              }}>
              Keep editing
            </button>
            <button type="button" className="destructive" onClick={() => {
                blocker.proceed();
              }}>
              Leave and lose changes
            </button>
          </div>
        </div>
      )}

      {conflict && base && (
        <section aria-labelledby="conflict-title" className="conflict" role="group">
          <h2 id="conflict-title" ref={conflictHeading} tabIndex={-1}>
            Someone saved a different version
          </h2>
          <p>
            This note changed after you opened it (version {String(conflict.server.version)}, saved {formatInstant(conflict.server.updatedAt)}).
            Nothing of yours was lost: your text is still in the editor.
          </p>
          <div className="conflict-columns">
            <div>
              <h3>Saved version</h3>
              <p className="muted">{conflict.server.title ?? 'Untitled note'}</p>
              <pre className="conflict-text" tabIndex={0} aria-label="Saved version text">
                {conflict.server.body}
              </pre>
            </div>
            <div>
              <h3>Your version</h3>
              <p className="muted">{title.trim() === '' ? 'Untitled note' : title}</p>
              <pre className="conflict-text" tabIndex={0} aria-label="Your version text">
                {body}
              </pre>
            </div>
          </div>
          <div className="actions">
            <button type="button" className="primary" onClick={() => void keepMine()} disabled={busy}>
              Keep my version
            </button>
            <button type="button" onClick={useSaved} disabled={busy}>
              Use the saved version
            </button>
          </div>
        </section>
      )}

      <form
        onSubmit={(event) => {
          event.preventDefault();
          void save();
        }}
        onKeyDown={onKeyDown}
        noValidate
      >
        <div className="field">
          <label htmlFor="note-title">Title (optional)</label>
          <input
            id="note-title"
            value={title}
            maxLength={200}
            readOnly={readOnly || busy}
            aria-invalid={fieldErrors.title ? true : undefined}
            aria-describedby={fieldErrors.title ? 'note-title-error' : undefined}
            onChange={(event) => {
              setTitle(event.target.value);
            }}
          />
          {fieldErrors.title && (
            <p id="note-title-error" className="field-error">
              {fieldErrors.title.join(' ')}
            </p>
          )}
        </div>

        <div className="field">
          <div className="field-head">
            <label htmlFor="note-body">Note text</label>
            <button
              type="button"
              aria-pressed={preview}
              onClick={() => {
                setPreview((value) => !value);
              }}
            >
              {preview ? 'Edit' : 'Preview'}
            </button>
          </div>
          {preview ? (
            <div aria-label="Preview of the note" role="region" className="preview-box">
              {body.trim() === '' ? <p className="muted">Nothing to preview yet.</p> : <MarkdownPreview source={body} />}
            </div>
          ) : (
            <textarea
              id="note-body"
              rows={14}
              value={body}
              readOnly={readOnly || busy}
              aria-invalid={fieldErrors.body ? true : undefined}
              aria-describedby={fieldErrors.body ? 'note-body-error' : 'note-body-hint'}
              onChange={(event) => {
                setBody(event.target.value);
              }}
            />
          )}
          {fieldErrors.body && (
            <p id="note-body-error" className="field-error">
              {fieldErrors.body.join(' ')}
            </p>
          )}
          <p id="note-body-hint" className="muted">
            Markdown is shown in the preview. Press Ctrl+Enter (or ⌘+Enter) to save.
          </p>
        </div>

        <TagPicker selected={tagIds} onChange={setTagIds} disabled={readOnly || busy} errors={fieldErrors.tagIds} />

        {!readOnly && (
          <div className="actions">
            <button type="submit" className="primary" disabled={busy || !dirty}>
              {busy ? 'Saving…' : base === null ? 'Create note' : 'Save changes'}
            </button>
            {dirty && <span className="muted">Unsaved changes</span>}
          </div>
        )}
      </form>

      {base && (
        <>
          <section aria-labelledby="note-actions-title" className="note-actions">
            <h2 id="note-actions-title">Note actions</h2>
            <div className="actions">
              {base.status === 'active' && (
                <>
                  <button type="button" aria-pressed={base.pinned} disabled={busy} onClick={() => void lifecycle(base.pinned ? 'unpin' : 'pin')}>
                    {base.pinned ? 'Unpin' : 'Pin'}
                  </button>
                  <button type="button" disabled={busy} onClick={() => void lifecycle('archive')}>
                    Archive
                  </button>
                </>
              )}
              {base.status !== 'active' && (
                <button type="button" disabled={busy} onClick={() => void lifecycle('restore')}>
                  Restore
                </button>
              )}
              {base.status !== 'trash' && (
                <button type="button" disabled={busy} onClick={() => void lifecycle('trash')}>
                  Move to trash
                </button>
              )}
              {base.status === 'trash' && (
                <button
                  type="button"
                  className="destructive"
                  ref={purgeButton}
                  disabled={busy}
                  onClick={() => {
                    setConfirmingPurge(true);
                  }}
                >
                  Delete permanently…
                </button>
              )}
            </div>
          </section>

          {confirmingPurge && (
            <ConfirmPanel
              title="Delete this note permanently?"
              confirmLabel="Delete permanently"
              busy={busy}
              onConfirm={() => void purge()}
              onCancel={() => {
                setConfirmingPurge(false);
                purgeButton.current?.focus();
              }}
            >
              <p>This note and its attachments will be removed for good. This cannot be undone.</p>
            </ConfirmPanel>
          )}

          <dl className="metadata">
            <div>
              <dt>Status</dt>
              <dd>{{ active: 'Active', archived: 'Archived', trash: 'In the trash' }[base.status]}</dd>
            </div>
            <div>
              <dt>Created</dt>
              <dd>
                <time dateTime={base.createdAt}>{formatInstant(base.createdAt)}</time>
              </dd>
            </div>
            <div>
              <dt>Last saved</dt>
              <dd>
                <time dateTime={base.updatedAt}>{formatInstant(base.updatedAt)}</time>
              </dd>
            </div>
            <div>
              <dt>Source</dt>
              <dd>{base.source}</dd>
            </div>
            <div>
              <dt>Version</dt>
              <dd>{String(base.version)}</dd>
            </div>
          </dl>
        </>
      )}
    </>
  );
}
