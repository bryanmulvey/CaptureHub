import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import type { AuthClient, AuthFailure, AuthResult, Session } from './authClient';

export type AuthState =
  | { status: 'loading' }
  | { status: 'anonymous'; unreachable: boolean }
  | { status: 'authenticated'; session: Session };

interface AuthContextValue {
  state: AuthState;
  signIn: (username: string, password: string) => Promise<AuthFailure | null>;
  signOut: () => Promise<AuthFailure | null>;
  changePassword: (currentPassword: string, newPassword: string) => Promise<AuthFailure | null>;
  /** The server said the session is over (401 on a request): show the sign-in page instead of a broken screen. */
  expire: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ client, children }: { client: AuthClient; children: ReactNode }) {
  const [state, setState] = useState<AuthState>({ status: 'loading' });

  useEffect(() => {
    let cancelled = false;
    void client.getSession().then((result) => {
      if (cancelled) return;
      if (result.ok && result.value) setState({ status: 'authenticated', session: result.value });
      else setState({ status: 'anonymous', unreachable: !result.ok });
    });
    return () => {
      cancelled = true;
    };
  }, [client]);

  async function run<T>(call: () => Promise<AuthResult<T>>, onSuccess: (value: T) => void): Promise<AuthFailure | null> {
    const result = await call();
    if (result.ok) {
      onSuccess(result.value);
      return null;
    }
    return result.failure;
  }

  const value: AuthContextValue = {
    state,
    expire: () => {
      setState((current) => (current.status === 'authenticated' ? { status: 'anonymous', unreachable: false } : current));
    },
    signIn: (username, password) =>
      run(
        () => client.login(username, password),
        (session) => {
          setState({ status: 'authenticated', session });
        },
      ),
    signOut: () =>
      run(
        () => client.logout(),
        () => {
          setState({ status: 'anonymous', unreachable: false });
        },
      ),
    changePassword: (currentPassword, newPassword) =>
      run(
        () => client.changePassword(currentPassword, newPassword),
        () => {
          setState({ status: 'anonymous', unreachable: false });
        },
      ),
  };

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used inside AuthProvider');
  return context;
}
