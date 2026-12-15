import { useState } from 'react';
import { Link, NavLink, Outlet } from 'react-router';
import { useAuth } from './auth/AuthProvider';

export function AppShell() {
  const { state, signOut } = useAuth();
  const [signOutError, setSignOutError] = useState<string | null>(null);

  async function onSignOut() {
    setSignOutError(null);
    const failure = await signOut();
    if (failure !== null) setSignOutError('Could not sign out. Check your connection and try again.');
  }

  return (
    <>
      <a className="skip-link" href="#main">
        Skip to content
      </a>
      <header className="app-header">
        <Link to="/" className="brand">
          Capture Hub
        </Link>
        {state.status === 'authenticated' && (
          <nav aria-label="Main" className="main-nav">
            <NavLink to="/capture">Capture</NavLink>
            <NavLink to="/inbox">Inbox</NavLink>
            <NavLink to="/archive">Archive</NavLink>
            <NavLink to="/trash">Trash</NavLink>
            <NavLink to="/tags">Tags</NavLink>
          </nav>
        )}
        {state.status === 'authenticated' && (
          <nav aria-label="Account">
            <span className="who">{state.session.username}</span>
            <Link to="/account/password">Change password</Link>
            <button type="button" onClick={() => void onSignOut()}>
              Sign out
            </button>
          </nav>
        )}
      </header>
      <p role="status" aria-live="polite" className="app-status">
        {signOutError}
      </p>
      <main id="main" tabIndex={-1}>
        <Outlet />
      </main>
    </>
  );
}
