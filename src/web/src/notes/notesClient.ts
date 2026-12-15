import type { Schemas } from '../api';
import { createTransport, failureOf, fail, ok, type ApiFailure, type ApiResult } from '../api/client';
import type { CsrfStore } from '../api/csrf';

export type Note = Schemas['Note'];
export type NoteSummary = Schemas['NoteSummary'];
export type NotePage = Schemas['NotePage'];

export type NoteView = 'active' | 'archived' | 'trash';

export type NoteFailure = ApiFailure;
export type NoteResult<T> = ApiResult<T>;

/** A partial update. A field that is absent is left alone; `title: null` clears the title; `tagIds` replaces the whole tag set. */
export interface NotePatch {
  title?: string | null;
  body?: string;
  pinned?: boolean;
  completed?: boolean;
  tagIds?: string[];
}

/** Which notes a list shows, beyond its lifecycle view. */
export interface NoteFilter {
  tagIds: string[];
  /** `all`: a note must have every selected tag; `any`: at least one. */
  tagMode: 'all' | 'any';
  /** Count the children (at any depth) of each selected tag as that tag. */
  includeDescendants: boolean;
}

export const NO_FILTER: NoteFilter = { tagIds: [], tagMode: 'all', includeDescendants: false };

export interface NewNote {
  title: string | null;
  body: string;
  tagIds?: string[];
}

export interface NotesClient {
  list: (view: NoteView, cursor: string | null, filter?: NoteFilter) => Promise<NoteResult<NotePage>>;
  get: (id: string) => Promise<NoteResult<Note>>;
  /** `idempotencyKey` makes a retry of the same submission safe: the server returns the first result instead of a second note. */
  create: (input: NewNote, idempotencyKey: string) => Promise<NoteResult<Note>>;
  update: (id: string, patch: NotePatch, version: number) => Promise<NoteResult<Note>>;
  archive: (id: string, version: number) => Promise<NoteResult<Note>>;
  trash: (id: string, version: number) => Promise<NoteResult<Note>>;
  restore: (id: string, version: number) => Promise<NoteResult<Note>>;
  purge: (id: string, version: number) => Promise<NoteResult<null>>;
}

const encode = encodeURIComponent;

/**
 * Talks to the note operations of /api/v1. Every write sends the CSRF token from the shared in-memory store, and the
 * version the caller last saw as `If-Match`, so a save never overwrites a change it has not seen.
 */
export function createNotesClient(fetchImpl?: typeof fetch, csrf?: CsrfStore): NotesClient {
  const { send, write, guard } = createTransport(fetchImpl, csrf);

  const noteResult = async (response: Response, expected: number): Promise<NoteResult<Note>> =>
    response.status === expected ? ok((await response.json()) as Note) : fail(await failureOf(response));

  return {
    list: (view, cursor, filter = NO_FILTER) =>
      guard(async () => {
        const params = new URLSearchParams({ status: view, limit: '30' });
        if (cursor) params.set('cursor', cursor);
        if (filter.tagIds.length > 0) {
          for (const id of filter.tagIds) params.append('tagIds', id);
          params.set('tagMode', filter.tagMode);
          if (filter.includeDescendants) params.set('includeDescendants', 'true');
        }
        const response = await send('GET', `/notes?${params.toString()}`);
        return response.ok ? ok((await response.json()) as NotePage) : fail(await failureOf(response));
      }),

    get: (id) => guard(async () => noteResult(await send('GET', `/notes/${encode(id)}`), 200)),

    create: (input, idempotencyKey) =>
      guard(async () => noteResult(await write('POST', '/notes', { body: input, key: idempotencyKey }), 201)),

    update: (id, patch, version) =>
      guard(async () => noteResult(await write('PATCH', `/notes/${encode(id)}`, { body: patch, version }), 200)),

    archive: (id, version) => guard(async () => noteResult(await write('POST', `/notes/${encode(id)}/archive`, { version }), 200)),

    trash: (id, version) => guard(async () => noteResult(await write('POST', `/notes/${encode(id)}/trash`, { version }), 200)),

    restore: (id, version) => guard(async () => noteResult(await write('POST', `/notes/${encode(id)}/restore`, { version }), 200)),

    purge: (id, version) =>
      guard(async () => {
        const response = await write('DELETE', `/notes/${encode(id)}`, { version });
        return response.status === 204 ? ok(null) : fail(await failureOf(response));
      }),
  };
}
