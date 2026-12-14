import type { Schemas } from '../api';

export type Session = Schemas['Session'];
type Problem = Schemas['Problem'];

/** What the UI can usefully distinguish. Messages shown to people live in the pages, not here. */
export type AuthFailure =
  | { kind: 'invalid_credentials' }
  | { kind: 'invalid_current_password' }
  | { kind: 'throttled'; retryAfterSeconds: number | null }
  | { kind: 'validation'; fieldErrors: Record<string, string[]> }
  | { kind: 'password_policy'; messages: string[] }
  | { kind: 'network' }
  | { kind: 'server'; status: number };

export type AuthResult<T> = { ok: true; value: T } | { ok: false; failure: AuthFailure };

export interface AuthClient {
  /** The current session, or null when signed out. */
  getSession: () => Promise<AuthResult<Session | null>>;
  login: (username: string, password: string) => Promise<AuthResult<Session>>;
  logout: () => Promise<AuthResult<null>>;
  changePassword: (currentPassword: string, newPassword: string) => Promise<AuthResult<null>>;
}

const CSRF_HEADER = 'X-CSRF-Token';

const ok = <T>(value: T): AuthResult<T> => ({ ok: true, value });
const fail = <T>(failure: AuthFailure): AuthResult<T> => ({ ok: false, failure });

async function readProblem(response: Response): Promise<Problem | null> {
  try {
    const body: unknown = await response.json();
    if (typeof body === 'object' && body !== null && 'code' in body && typeof body.code === 'string') {
      return body as Problem;
    }
  } catch {
    // not JSON: fall through to a generic failure
  }
  return null;
}

function retryAfter(response: Response): number | null {
  const seconds = Number(response.headers.get('Retry-After'));
  return Number.isFinite(seconds) && seconds > 0 ? Math.ceil(seconds) : null;
}

/**
 * Talks to /api/v1/auth/*. Sessions travel in an HttpOnly cookie the page cannot read, and the anti-CSRF token is kept in
 * memory only: nothing here is written to localStorage, sessionStorage or IndexedDB (spec 07/08).
 */
export function createAuthClient(fetchImpl: typeof fetch = (...args) => fetch(...args)): AuthClient {
  let csrfToken: string | null = null;

  async function send(path: string, method: 'GET' | 'POST', options: { body?: string; token?: string | null } = {}): Promise<Response> {
    const headers = new Headers();
    if (options.body !== undefined) headers.set('Content-Type', 'application/json');
    if (options.token) headers.set(CSRF_HEADER, options.token);
    const init: RequestInit = { method, headers, credentials: 'same-origin', cache: 'no-store' };
    if (options.body !== undefined) init.body = options.body;
    return fetchImpl(path, init);
  }

  async function fetchAnonymousToken(): Promise<string> {
    const response = await send('/api/v1/auth/csrf', 'GET');
    if (!response.ok) throw new Error('csrf');
    const body = (await response.json()) as Schemas['Csrf'];
    return body.csrfToken;
  }

  /** Failure mapping shared by the write operations. */
  async function failureOf(response: Response): Promise<AuthFailure> {
    const problem = await readProblem(response);
    switch (response.status) {
      case 401:
        return { kind: 'invalid_credentials' };
      case 429:
        return { kind: 'throttled', retryAfterSeconds: retryAfter(response) };
      case 422:
        if (problem?.code === 'invalid_current_password') return { kind: 'invalid_current_password' };
        if (problem?.code === 'password_policy') {
          return { kind: 'password_policy', messages: problem.errors?.newPassword ?? [] };
        }
        return { kind: 'validation', fieldErrors: problem?.errors ?? {} };
      default:
        return { kind: 'server', status: response.status };
    }
  }

  async function guard<T>(run: () => Promise<AuthResult<T>>): Promise<AuthResult<T>> {
    try {
      return await run();
    } catch {
      return fail({ kind: 'network' });
    }
  }

  /** A signed-in write. If the server says the CSRF token is stale (403), fetch a fresh one once and retry. */
  async function signedInWrite(path: string, body: unknown): Promise<Response> {
    const attempt = () => send(path, 'POST', body === undefined ? { token: csrfToken } : { body: JSON.stringify(body), token: csrfToken });
    const first = await attempt();
    if (first.status !== 403) return first;
    const refreshed = await send('/api/v1/auth/session', 'GET');
    if (!refreshed.ok) return first;
    csrfToken = ((await refreshed.json()) as Session).csrfToken;
    return attempt();
  }

  return {
    getSession: () =>
      guard(async () => {
        const response = await send('/api/v1/auth/session', 'GET');
        if (response.status === 401) {
          csrfToken = null;
          return ok(null);
        }
        if (!response.ok) return fail({ kind: 'server', status: response.status });
        const session = (await response.json()) as Session;
        csrfToken = session.csrfToken;
        return ok(session);
      }),

    login: (username, password) =>
      guard(async () => {
        const post = async (token: string) =>
          send('/api/v1/auth/login', 'POST', { body: JSON.stringify({ username, password }), token });
        let response = await post(await fetchAnonymousToken());
        if (response.status === 403) response = await post(await fetchAnonymousToken()); // stale token: once more
        if (response.ok) {
          const session = (await response.json()) as Session;
          csrfToken = session.csrfToken; // bound to the new signed-in identity
          return ok(session);
        }
        return fail(await failureOf(response));
      }),

    logout: () =>
      guard(async () => {
        const response = await signedInWrite('/api/v1/auth/logout', undefined);
        csrfToken = null;
        // 401 means the session had already ended: the goal (signed out) is met either way.
        if (response.status === 204 || response.status === 401) return ok(null);
        return fail(await failureOf(response));
      }),

    changePassword: (currentPassword, newPassword) =>
      guard(async () => {
        const response = await signedInWrite('/api/v1/auth/password', { currentPassword, newPassword });
        if (response.status === 204) {
          csrfToken = null; // every session was revoked, this one included
          return ok(null);
        }
        return fail(await failureOf(response));
      }),
  };
}
