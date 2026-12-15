import { useInfiniteQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../auth/AuthProvider';
import { ConfirmPanel } from './ConfirmPanel';
import { describeFailure, formatInstant } from './format';
import { useNotesClient } from './NotesProvider';
import type { NoteFailure, NoteSummary, NoteView } from './notesClient';

const TITLES: Record<NoteView, string> = { active: 'Inbox', archived: 'Archive', trash: 'Trash' };
const EMPTY: Record<NoteView, string> = {
  active: 'Nothing in your inbox yet.',
  archived: 'Nothing is archived.',
  trash: 'The trash is empty.',
};

/** The list of notes for one lifecycle view: inbox (active), archive or trash. */
export function NoteListPage({ view }: { view: NoteView }) {
  const notes = useNotesClient();
  const auth = useAuth();
  const queryClient = useQueryClient();
  const [message, setMessage] = useState('');
  const [busyId, setBusyId] = useState<string | null>(null);
  const [confirming, setConfirming] = useState<NoteSummary | null>(null);
  const lastTrigger = useRef<HTMLElement | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  const query = useInfiniteQuery({
    queryKey: ['notes', view],
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) => {
      const result = await notes.list(view, pageParam);
      if (!result.ok) throw new ListFailure(result.failure);
      return result.value;
    },
    getNextPageParam: (page) => page.nextCursor,
  });

  // Pages can overlap when notes change between requests; show each note once, in the order first seen (spec 05).
  const items = (() => {
    const seen = new Set<string>();
    const unique: NoteSummary[] = [];
    for (const page of query.data?.pages ?? []) {
      for (const item of page.items) {
        if (!seen.has(item.id)) {
          seen.add(item.id);
          unique.push(item);
        }
      }
    }
    return unique;
  })();

  async function act(note: NoteSummary, action: 'archive' | 'trash' | 'restore' | 'purge') {
    setBusyId(note.id);
    setMessage('');
    const label = { archive: 'archive the note', trash: 'move the note to the trash', restore: 'restore the note', purge: 'delete the note' }[action];
    const result = action === 'purge' ? await notes.purge(note.id, note.version) : await notes[action](note.id, note.version);
    setBusyId(null);
    if (!result.ok) {
      if (result.failure.kind === 'unauthenticated') auth.expire();
      setMessage(describeFailure(result.failure, label));
      if (result.failure.kind === 'stale') await queryClient.invalidateQueries({ queryKey: ['notes'] });
      return;
    }
    setMessage(
      { archive: 'Note archived.', trash: 'Note moved to the trash.', restore: 'Note restored to your inbox.', purge: 'Note deleted permanently.' }[action],
    );
    setConfirming(null);
    queryClient.removeQueries({ queryKey: ['note', note.id] });
    await queryClient.invalidateQueries({ queryKey: ['notes'] });
    heading.current?.focus(); // the control that was used is gone from the list; keep keyboard focus somewhere sensible
  }

  const failure = query.error instanceof ListFailure ? query.error.failure : query.isError ? ({ kind: 'network' } as const) : null;
  const sessionEnded = failure?.kind === 'unauthenticated';
  useEffect(() => {
    if (sessionEnded) auth.expire();
  }, [sessionEnded, auth]);

  return (
    <>
      <div className="page-head">
        <h1 ref={heading} tabIndex={-1}>
          {TITLES[view]}
        </h1>
        {view === 'active' && (
          <Link className="button primary" to="/notes/new">
            New note
          </Link>
        )}
      </div>
      {view === 'trash' && (
        <p className="muted">
          Notes in the trash are deleted automatically after the retention period (30 days unless your operator changed it). Restore a
          note to keep it.
        </p>
      )}
      <p role="status" aria-live="polite" className="status-line">
        {message}
      </p>

      {query.isPending && <p role="status">Loading notes…</p>}
      {failure && failure.kind !== 'unauthenticated' && (
        <p role="alert">
          {describeFailure(failure, 'load your notes')}{' '}
          <button type="button" onClick={() => void query.refetch()}>
            Try again
          </button>
        </p>
      )}
      {!query.isPending && !failure && items.length === 0 && <p>{EMPTY[view]}</p>}

      {items.length > 0 && (
        <ul className="note-list" aria-label={`${TITLES[view]} notes`}>
          {items.map((note) => (
            <li key={note.id} className="note-card">
              <div className="note-card-main">
                <h2>
                  <Link to={`/notes/${note.id}`}>{note.title ?? 'Untitled note'}</Link>
                  {note.pinned && <span className="badge">Pinned</span>}
                </h2>
                {note.snippet !== '' && <p className="snippet">{note.snippet}</p>}
                <p className="meta">
                  <time dateTime={note.updatedAt}>Updated {formatInstant(note.updatedAt)}</time>
                  {note.tags.length > 0 && <span> · {note.tags.map((tag) => tag.name).join(', ')}</span>}
                  {note.attachmentCount > 0 && <span> · {String(note.attachmentCount)} attachments</span>}
                </p>
              </div>
              {view !== 'active' && (
                <div className="note-card-actions">
                  <button type="button" disabled={busyId === note.id} onClick={() => void act(note, 'restore')}>
                    Restore
                  </button>
                  {view === 'archived' && (
                    <button type="button" disabled={busyId === note.id} onClick={() => void act(note, 'trash')}>
                      Move to trash
                    </button>
                  )}
                  {view === 'trash' && (
                    <button
                      type="button"
                      className="destructive"
                      disabled={busyId === note.id}
                      onClick={(event) => {
                        lastTrigger.current = event.currentTarget;
                        setConfirming(note);
                      }}
                    >
                      Delete permanently…
                    </button>
                  )}
                </div>
              )}
            </li>
          ))}
        </ul>
      )}

      {query.hasNextPage && (
        <p>
          <button type="button" onClick={() => void query.fetchNextPage()} disabled={query.isFetchingNextPage}>
            {query.isFetchingNextPage ? 'Loading…' : 'Load more'}
          </button>
        </p>
      )}

      {confirming && (
        <ConfirmPanel
          title="Delete this note permanently?"
          confirmLabel="Delete permanently"
          busy={busyId === confirming.id}
          onConfirm={() => void act(confirming, 'purge')}
          onCancel={() => {
            setConfirming(null);
            lastTrigger.current?.focus();
          }}
        >
          <p>
            “{confirming.title ?? 'Untitled note'}” and its attachments will be removed for good. This cannot be undone.
          </p>
        </ConfirmPanel>
      )}
    </>
  );
}

class ListFailure extends Error {
  constructor(readonly failure: NoteFailure) {
    super(failure.kind);
  }
}
