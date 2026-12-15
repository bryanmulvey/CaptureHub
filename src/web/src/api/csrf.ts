import type { Schemas } from '.';

/**
 * The anti-CSRF token for the signed-in browser session. It lives in memory only (never in localStorage, sessionStorage or
 * IndexedDB, spec 07/08) and is shared by every API client so a refresh made by one is seen by all.
 */
export interface CsrfStore {
  token: string | null;
}

export const createCsrfStore = (): CsrfStore => ({ token: null });

export const CSRF_HEADER = 'X-CSRF-Token';

/** Asks the server for the session's current token. Returns false when there is no signed-in session. */
export async function refreshCsrfToken(store: CsrfStore, fetchImpl: typeof fetch): Promise<boolean> {
  const response = await fetchImpl('/api/v1/auth/session', { method: 'GET', credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) return false;
  store.token = ((await response.json()) as Schemas['Session']).csrfToken;
  return true;
}
