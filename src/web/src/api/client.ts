import type { Schemas } from '.';
import { CSRF_HEADER, createCsrfStore, refreshCsrfToken, type CsrfStore } from './csrf';

type Problem = Schemas['Problem'];

/** What the UI can usefully tell apart. The wording people read lives in the pages. */
export type ApiFailure =
  | { kind: 'not_found' }
  /** 409: the request conflicts with the current state (a trashed note cannot be edited, a sibling tag has that name). */
  | { kind: 'wrong_state'; detail: string | null }
  /** 412: someone else saved first. */
  | { kind: 'stale' }
  | { kind: 'validation'; fieldErrors: Record<string, string[]> }
  | { kind: 'unauthenticated' }
  | { kind: 'network' }
  | { kind: 'server'; status: number };

export type ApiResult<T> = { ok: true; value: T } | { ok: false; failure: ApiFailure };

export const BASE = '/api/v1';

export const ok = <T>(value: T): ApiResult<T> => ({ ok: true, value });
export const fail = <T>(failure: ApiFailure): ApiResult<T> => ({ ok: false, failure });

/** The quoted decimal an `If-Match` header carries. */
export const etag = (version: number) => `"${String(version)}"`;

async function readProblem(response: Response): Promise<Problem | null> {
  try {
    const body: unknown = await response.json();
    if (typeof body === 'object' && body !== null && 'code' in body && typeof body.code === 'string') return body as Problem;
  } catch {
    // not JSON: a generic failure follows
  }
  return null;
}

export async function failureOf(response: Response): Promise<ApiFailure> {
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

export interface SendOptions {
  body?: unknown;
  version?: number;
  key?: string;
}

export interface ApiTransport {
  /** A read, or any request whose response the caller interprets itself. Writes use `write`. */
  send: (method: string, path: string, options?: SendOptions) => Promise<Response>;
  /** A write: if the server says the CSRF token is stale (403), fetch a fresh one once and send the same request again. */
  write: (method: string, path: string, options?: SendOptions) => Promise<Response>;
  /** Turns a thrown network error into a failure result. */
  guard: <T>(run: () => Promise<ApiResult<T>>) => Promise<ApiResult<T>>;
}

/**
 * The shared plumbing of the /api/v1 clients: same-origin credentials, the in-memory CSRF token on every unsafe request, the
 * version the caller last saw as `If-Match`, and one automatic retry after a stale CSRF token.
 */
export function createTransport(fetchImpl: typeof fetch = (...args) => fetch(...args), csrf: CsrfStore = createCsrfStore()): ApiTransport {
  async function send(method: string, path: string, options: SendOptions = {}): Promise<Response> {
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

  async function write(method: string, path: string, options: SendOptions = {}): Promise<Response> {
    const first = await send(method, path, options);
    if (first.status !== 403) return first;
    const problem = await readProblem(first.clone());
    if (problem?.code !== 'csrf_invalid' || !(await refreshCsrfToken(csrf, fetchImpl))) return first;
    return send(method, path, options);
  }

  async function guard<T>(run: () => Promise<ApiResult<T>>): Promise<ApiResult<T>> {
    try {
      return await run();
    } catch {
      return fail({ kind: 'network' });
    }
  }

  return { send, write, guard };
}
