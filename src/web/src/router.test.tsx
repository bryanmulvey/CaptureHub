import { render, screen } from '@testing-library/react';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it } from 'vitest';
import type { AuthClient, AuthResult, Session } from './auth/authClient';
import { createTestRouter } from './router';

const alice: Session = { ownerId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', username: 'alice', csrfToken: 't' };
const signedIn: AuthClient = {
  getSession: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session | null>),
  login: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session>),
  logout: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
  changePassword: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
};

describe('routing shell', () => {
  it('renders the start page with a skip link and a main landmark for a signed-in owner', async () => {
    render(<RouterProvider router={createTestRouter(['/'], signedIn)} />);
    expect(await screen.findByRole('heading', { level: 1, name: 'Capture Hub' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Skip to content' })).toHaveAttribute('href', '#main');
    expect(screen.getByRole('main')).toBeInTheDocument();
  });

  it('renders a not-found page with a way back for unknown client routes', async () => {
    render(<RouterProvider router={createTestRouter(['/nope/nothing'], signedIn)} />);
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Back to start' })).toHaveAttribute('href', '/');
  });
});
