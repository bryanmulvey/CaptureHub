import type { Schemas } from '../api';
import { CSRF_HEADER, createCsrfStore, refreshCsrfToken, type CsrfStore } from '../api/csrf';

export type Note = Schemas['Note'];
export type NoteSummary = Schemas['NoteSummary'];
export type NotePage = Schemas['NotePage'];
type Problem = Schemas['Problem'];

export type NoteView = 'active' | 'archived' | 'trash';

/** What the UI can usefully tell apart. The wording people read lives in the pages. */
export type NoteFailure =
  | { kind: 'not_found' }
  /** 409: the lifecycle does not allow this from the note's current status (for example editing a trashed note). */
  | { kind: 'wrong_state'; detail: string | null }
  /** 412: someone else saved first. */
  | { kind: 'stale' }
  | { kind: 'validation'; fieldErrors: Record<string, string[]> }
  | { kind: 'unauthenticated' }
  | { kind: 'network' }
  | { kind: 'server'; status: number };

export type NoteResult<T> = { ok: true; value: T } | { ok: false; failure: NoteFailure };

/** A partial update. A field that is absent is left alone; `title: null` clears the title. */
export interface NotePatch {
  title?: string | null;
  body?: string;
  pinned?: boolean;
  completed?: boolean;
}

export interface NotesClient {
  list: (view: NoteView, cursor: string | null) => Promise<NoteResult<NotePage>>;
  get: (id: string) => Promise<NoteResult<Note>>;
  /** `idempotencyKey` makes a retry of the same submission safe: the server returns the first result instead of a second note. */
  create: (input: { title: string | null; body: string }, idempotencyKey: string) => Promise<NoteResult<Note>>;
  update: (id: string, patch: NotePatch, version: number) => Promise<NoteResult<Note>>;
  archive: (id: string, version: number) => Promise<NoteResult<Note>>;
  trash: (id: string, version: number) => Promise<NoteResult<Note>>;
  restore: (id: string, version: number) => Promise<NoteResult<Note>>;
  purge: (id: string, version: number) => Promise<NoteResult<null>>;
}

const BASE = '/api/v1';

const ok = <T>(value: T): NoteResult<T> => ({ ok: true, value });
const fail = <T>(failure: NoteFailure): NoteResult<T> => ({ ok: false, failure });
const etag = (version: number) => `"${String(version)}"`;

async function readProblem(response: Response): Promise<Problem | null> {
  try {
    const body: unknown = await response.json();
    if (typeof body === 'object' && body !== null && 'code' in body && typeof body.code === 'string') return body as Problem;
  } catch {
    // not JSON: a generic failure follows
  }
  return null;
}

async function failureOf(response: Response): Promise<NoteFailure> {
  switch (response.status) {
    case 401:
      return { kind: 'unauthenticated' };
    case 404:
      return { kind: 'not_found' };
    case 412:
      return { kind: 'stale' };
    case 409: {
      const problem = await readProblem(response);
      return { kind: 'wrong_state', detail: problem?.detail ?? null };
    }
    case 422: {
      const problem = await readProblem(response);
      return { kind: 'validation', fieldErrors: problem?.errors ?? {} };
    }
    default:
      return { kind: 'server', status: response.status };
  }
}

/**
 * Talks to the note operations of /api/v1. Every write sends the CSRF token from the shared in-memory store, and the
 * version the caller last saw as `If-Match`, so a save never overwrites a change it has not seen.
 */
export function createNotesClient(fetchImpl: typeof fetch = (...args) => fetch(...args), csrf: CsrfStore = createCsrfStore()): NotesClient {
  async function send(method: string, path: string, options: { body?: unknown; version?: number; key?: string } = {}): Promise<Response> {
    const headers = new Headers();
    const init: RequestInit = { method, headers, credentials: 'same-origin', cache: 'no-store' };
    if (options.body !== undefined) {
      headers.set('Content-Type', 'application/json');
      init.body = JSON.stringify(options.body);
    }
    if (options.version !== undefined) headers.set('If-Match', etag(options.version));
    if (options.key !== undefined) headers.set('Idempotency-Key', options.key);
    if (method !== 'GET' && csrf.token) headers.set(CSRF_HEADER, csrf.token);
    return fetchImpl(`${BASE}${path}`, init);
  }

  /** A write: if the server says the CSRF token is stale (403), fetch a fresh one once and send the same request again. */
  async function write(method: string, path: string, options: { body?: unknown; version?: number; key?: string } = {}): Promise<Response> {
    const first = await send(method, path, options);
    if (first.status !== 403) return first;
    const problem = await readProblem(first.clone());
    if (problem?.code !== 'csrf_invalid' || !(await refreshCsrfToken(csrf, fetchImpl))) return first;
    return send(method, path, options);
  }

  async function guard<T>(run: () => Promise<NoteResult<T>>): Promise<NoteResult<T>> {
    try {
      return await run();
    } catch {
      return fail({ kind: 'network' });
    }
  }

  const noteResult = async (response: Response, expected: number): Promise<NoteResult<Note>> =>
    response.status === expected ? ok((await response.json()) as Note) : fail(await failureOf(response));

  return {
    list: (view, cursor) =>
      guard(async () => {
        const params = new URLSearchParams({ status: view, limit: '30' });
        if (cursor) params.set('cursor', cursor);
        const response = await send('GET', `/notes?${params.toString()}`);
        return response.ok ? ok((await response.json()) as NotePage) : fail(await failureOf(response));
      }),

    get: (id) =>
      guard(async () => noteResult(await send('GET', `/notes/${encodeURIComponent(id)}`), 200)),

    create: (input, idempotencyKey) =>
      guard(async () => noteResult(await write('POST', '/notes', { body: input, key: idempotencyKey }), 201)),

    update: (id, patch, version) =>
      guard(async () => noteResult(await write('PATCH', `/notes/${encodeURIComponent(id)}`, { body: patch, version }), 200)),

    archive: (id, version) =>
      guard(async () => noteResult(await write('POST', `/notes/${encodeURIComponent(id)}/archive`, { version }), 200)),

    trash: (id, version) =>
      guard(async () => noteResult(await write('POST', `/notes/${encodeURIComponent(id)}/trash`, { version }), 200)),

    restore: (id, version) =>
      guard(async () => noteResult(await write('POST', `/notes/${encodeURIComponent(id)}/restore`, { version }), 200)),

    purge: (id, version) =>
      guard(async () => {
        const response = await write('DELETE', `/notes/${encodeURIComponent(id)}`, { version });
        return response.status === 204 ? ok(null) : fail(await failureOf(response));
      }),
  };
}
