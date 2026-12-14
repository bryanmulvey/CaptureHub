import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it, vi } from 'vitest';
import type { AuthClient, AuthResult, Session } from '../auth/authClient';
import { createTestRouter } from '../router';
import { safeDestination } from './LoginPage';

const alice: Session = { ownerId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', username: 'alice', csrfToken: 't' };

function fakeClient(overrides: Partial<AuthClient> = {}): AuthClient {
  return {
    getSession: () => Promise.resolve({ ok: true, value: null } as AuthResult<Session | null>),
    login: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session>),
    logout: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
    changePassword: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
    ...overrides,
  };
}

const renderAt = (path: string, client: AuthClient) => render(<RouterProvider router={createTestRouter([path], client)} />);

describe('login flow', () => {
  it('sends a signed-out visitor from a protected page to the login form, with labelled fields', async () => {
    renderAt('/', fakeClient());
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in to Capture Hub' })).toBeInTheDocument();
    expect(screen.getByLabelText('Username')).toHaveAttribute('autocomplete', 'username');
    const password = screen.getByLabelText('Password');
    expect(password).toHaveAttribute('type', 'password');
    expect(password).toHaveAttribute('autocomplete', 'current-password');
  });

  it('signs in, returns to the page that asked for it, and shows the account navigation', async () => {
    const login = vi.fn(() => Promise.resolve({ ok: true, value: alice } as AuthResult<Session>));
    renderAt('/account/password', fakeClient({ login }));
    await userEvent.type(await screen.findByLabelText('Username'), 'alice');
    await userEvent.type(screen.getByLabelText('Password'), 'a long enough passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('heading', { name: 'Change password' })).toBeInTheDocument();
    expect(login).toHaveBeenCalledWith('alice', 'a long enough passphrase');
    expect(screen.getByRole('navigation', { name: 'Account' })).toHaveTextContent('alice');
  });

  it('announces a generic error for wrong credentials, clears the password and keeps the username', async () => {
    const login = vi.fn(() => Promise.resolve({ ok: false, failure: { kind: 'invalid_credentials' } } as AuthResult<Session>));
    renderAt('/login', fakeClient({ login }));
    await userEvent.type(await screen.findByLabelText('Username'), 'alice');
    await userEvent.type(screen.getByLabelText('Password'), 'wrong password');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    const alert = await screen.findByText('The username or password is not correct.');
    expect(alert).toHaveAttribute('role', 'alert');
    expect(screen.getByLabelText('Password')).toHaveValue('');
    expect(screen.getByLabelText('Password')).toHaveFocus();
    expect(screen.getByLabelText('Username')).toHaveValue('alice');
  });

  it('tells the person how long to wait when throttled', async () => {
    const login = vi.fn(() =>
      Promise.resolve({ ok: false, failure: { kind: 'throttled', retryAfterSeconds: 840 } } as AuthResult<Session>),
    );
    renderAt('/login', fakeClient({ login }));
    await userEvent.type(await screen.findByLabelText('Username'), 'alice');
    await userEvent.type(screen.getByLabelText('Password'), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByText(/Too many attempts\. Try again in about 14 minute/)).toBeInTheDocument();
  });

  it('disables the button while signing in so a double submit sends one request', async () => {
    let finish: (value: AuthResult<Session>) => void = () => undefined;
    const login = vi.fn(
      () =>
        new Promise<AuthResult<Session>>((resolve) => {
          finish = resolve;
        }),
    );
    renderAt('/login', fakeClient({ login }));
    await userEvent.type(await screen.findByLabelText('Username'), 'alice');
    await userEvent.type(screen.getByLabelText('Password'), 'pw{Enter}');

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Signing in…' })).toBeDisabled();
    });
    await userEvent.keyboard('{Enter}');
    expect(login).toHaveBeenCalledTimes(1);
    finish({ ok: true, value: alice });
    await screen.findByRole('navigation', { name: 'Account' });
  });

  it('signs out from the header and returns to the login form', async () => {
    const logout = vi.fn(() => Promise.resolve({ ok: true, value: null } as AuthResult<null>));
    renderAt('/', fakeClient({ getSession: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session | null>), logout }));
    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }));

    expect(await screen.findByRole('heading', { name: 'Sign in to Capture Hub' })).toBeInTheDocument();
    expect(logout).toHaveBeenCalledTimes(1);
  });

  it('keeps the person signed in and says so when sign-out fails', async () => {
    const logout = vi.fn(() => Promise.resolve({ ok: false, failure: { kind: 'network' } } as AuthResult<null>));
    renderAt('/', fakeClient({ getSession: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session | null>), logout }));
    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }));

    expect(await screen.findByText('Could not sign out. Check your connection and try again.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
  });

  it('only honours same-origin destinations after login', () => {
    expect(safeDestination('/account/password')).toBe('/account/password');
    expect(safeDestination('https://evil.example/')).toBe('/');
    expect(safeDestination('//evil.example')).toBe('/');
    expect(safeDestination('/login')).toBe('/');
    expect(safeDestination(undefined)).toBe('/');
  });
});

describe('change password page', () => {
  const signedIn = (changePassword: AuthClient['changePassword']) =>
    fakeClient({ getSession: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session | null>), changePassword });

  it('rejects a mismatched confirmation without calling the server', async () => {
    const changePassword = vi.fn(() => Promise.resolve({ ok: true, value: null } as AuthResult<null>));
    renderAt('/account/password', signedIn(changePassword));
    await userEvent.type(await screen.findByLabelText('Current password'), 'old password here');
    await userEvent.type(screen.getByLabelText('New password'), 'a brand new long passphrase');
    await userEvent.type(screen.getByLabelText('Confirm new password'), 'a different long passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText('The new password and its confirmation do not match.')).toHaveAttribute('role', 'alert');
    expect(changePassword).not.toHaveBeenCalled();
  });

  it('shows the server reason for a wrong current password and focuses that field', async () => {
    const changePassword = vi.fn(() => Promise.resolve({ ok: false, failure: { kind: 'invalid_current_password' } } as AuthResult<null>));
    renderAt('/account/password', signedIn(changePassword));
    await userEvent.type(await screen.findByLabelText('Current password'), 'old password here');
    await userEvent.type(screen.getByLabelText('New password'), 'a brand new long passphrase');
    await userEvent.type(screen.getByLabelText('Confirm new password'), 'a brand new long passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText('The current password is not correct.')).toBeInTheDocument();
    expect(screen.getByLabelText('Current password')).toHaveFocus();
  });

  it('lands on the login form after a successful change because every session ended', async () => {
    const changePassword = vi.fn(() => Promise.resolve({ ok: true, value: null } as AuthResult<null>));
    renderAt('/account/password', signedIn(changePassword));
    await userEvent.type(await screen.findByLabelText('Current password'), 'old password here');
    await userEvent.type(screen.getByLabelText('New password'), 'a brand new long passphrase');
    await userEvent.type(screen.getByLabelText('Confirm new password'), 'a brand new long passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByRole('heading', { name: 'Sign in to Capture Hub' })).toBeInTheDocument();
  });
});
