import { useId, useRef, useState, type SyntheticEvent } from 'react';
import type { AuthFailure } from '../auth/authClient';
import { useAuth } from '../auth/AuthProvider';

const MIN_LENGTH = 14;
const MAX_LENGTH = 1024;

function describe(failure: AuthFailure): { field: 'current' | 'new' | 'form'; message: string } {
  switch (failure.kind) {
    case 'invalid_current_password':
      return { field: 'current', message: 'The current password is not correct.' };
    case 'password_policy':
      return { field: 'new', message: failure.messages.join(' ') || 'That password is not acceptable.' };
    case 'validation':
      return { field: 'new', message: `Use ${String(MIN_LENGTH)} to ${String(MAX_LENGTH)} characters for the new password.` };
    case 'throttled':
      return { field: 'form', message: 'Too many attempts. Try again in a few minutes.' };
    case 'network':
      return { field: 'form', message: 'Capture Hub could not be reached. Nothing was changed.' };
    default:
      return { field: 'form', message: 'Something went wrong on the server. Nothing was changed.' };
  }
}

export function ChangePasswordPage() {
  const { changePassword } = useAuth();
  const currentRef = useRef<HTMLInputElement>(null);
  const newRef = useRef<HTMLInputElement>(null);
  const confirmRef = useRef<HTMLInputElement>(null);
  const [error, setError] = useState<{ field: 'current' | 'new' | 'form'; message: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const hintId = useId();
  const errorId = useId();

  async function onSubmit(event: SyntheticEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const current = currentRef.current?.value ?? '';
    const next = newRef.current?.value ?? '';
    if (next !== (confirmRef.current?.value ?? '')) {
      setError({ field: 'new', message: 'The new password and its confirmation do not match.' });
      newRef.current?.focus();
      return;
    }
    setBusy(true);
    setError(null);
    const failure = await changePassword(current, next);
    setBusy(false);
    if (failure === null) return; // every session ended; the router now shows the login page
    const shown = describe(failure);
    setError(shown);
    (shown.field === 'current' ? currentRef : newRef).current?.focus();
  }

  return (
    <>
      <h1>Change password</h1>
      <p>Changing your password signs you out everywhere, including here.</p>
      <form onSubmit={(event) => void onSubmit(event)} className="form" aria-describedby={error ? errorId : undefined} noValidate>
        <div className="field">
          <label htmlFor="current-password">Current password</label>
          <input id="current-password" ref={currentRef} type="password" autoComplete="current-password" required />
        </div>
        <div className="field">
          <label htmlFor="new-password">New password</label>
          <input
            id="new-password"
            ref={newRef}
            type="password"
            autoComplete="new-password"
            minLength={MIN_LENGTH}
            maxLength={MAX_LENGTH}
            aria-describedby={hintId}
            required
          />
          <span id={hintId} className="hint">
            At least {String(MIN_LENGTH)} characters. A few ordinary words work well.
          </span>
        </div>
        <div className="field">
          <label htmlFor="confirm-password">Confirm new password</label>
          <input id="confirm-password" ref={confirmRef} type="password" autoComplete="new-password" required />
        </div>
        <p id={errorId} className="form-error" role="alert">
          {error?.message}
        </p>
        <button type="submit" className="primary" disabled={busy} aria-disabled={busy}>
          {busy ? 'Changing…' : 'Change password'}
        </button>
      </form>
    </>
  );
}
