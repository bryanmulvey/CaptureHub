import { useId, useRef, useState, type SyntheticEvent } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router';
import type { AuthFailure } from '../auth/authClient';
import { useAuth } from '../auth/AuthProvider';

/** Only same-origin paths are honoured as a post-login destination (no open redirects). */
export function safeDestination(from: unknown): string {
  return typeof from === 'string' && from.startsWith('/') && !from.startsWith('//') && !from.startsWith('/login') ? from : '/';
}

export function describeLoginFailure(failure: AuthFailure): string {
  switch (failure.kind) {
    case 'invalid_credentials':
      return 'The username or password is not correct.';
    case 'throttled':
      return failure.retryAfterSeconds
        ? `Too many attempts. Try again in about ${String(Math.ceil(failure.retryAfterSeconds / 60))} minute(s).`
        : 'Too many attempts. Try again in a few minutes.';
    case 'validation':
      return 'Enter both a username and a password.';
    case 'network':
      return 'Capture Hub could not be reached. Check your connection and try again.';
    default:
      return 'Something went wrong on the server. Try again shortly.';
  }
}

export function LoginPage() {
  const { state, signIn } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const errorId = useId();
  const usernameRef = useRef<HTMLInputElement>(null);
  const passwordRef = useRef<HTMLInputElement>(null);
  const destination = safeDestination((location.state as { from?: unknown } | null)?.from);

  if (state.status === 'authenticated') {
    return <Navigate to={destination} replace />;
  }

  async function onSubmit(event: SyntheticEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const username = usernameRef.current?.value ?? '';
    const password = passwordRef.current?.value ?? '';
    setBusy(true);
    setError(null);
    const failure = await signIn(username, password);
    setBusy(false);
    if (failure === null) {
      void navigate(destination, { replace: true });
      return;
    }
    setError(describeLoginFailure(failure));
    if (passwordRef.current) {
      passwordRef.current.value = ''; // never leave a rejected password sitting in the field
      passwordRef.current.focus();
    }
  }

  return (
    <>
      <h1>Sign in to Capture Hub</h1>
      {state.status === 'anonymous' && state.unreachable && (
        <p role="alert">Capture Hub could not be reached. You can still try to sign in.</p>
      )}
      <form onSubmit={(event) => void onSubmit(event)} className="form" aria-describedby={error ? errorId : undefined} noValidate>
        <div className="field">
          <label htmlFor="username">Username</label>
          <input
            id="username"
            name="username"
            ref={usernameRef}
            type="text"
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            required
            autoFocus
          />
        </div>
        <div className="field">
          <label htmlFor="password">Password</label>
          <input id="password" name="password" ref={passwordRef} type="password" autoComplete="current-password" required />
        </div>
        <p id={errorId} className="form-error" role="alert">
          {error}
        </p>
        <button type="submit" className="primary" disabled={busy} aria-disabled={busy}>
          {busy ? 'Signing in…' : 'Sign in'}
        </button>
      </form>
    </>
  );
}
