import type { AuthClient, AuthResult, Session } from './authClient';

export const alice: Session = { ownerId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', username: 'alice', csrfToken: 't' };

/** An auth client for a signed-in owner. */
export const signedIn: AuthClient = {
  getSession: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session | null>),
  login: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session>),
  logout: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
  changePassword: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
};
