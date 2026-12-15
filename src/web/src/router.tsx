import { createBrowserRouter, createMemoryRouter, Navigate, type RouteObject } from 'react-router';
import { createCsrfStore } from './api/csrf';
import { AppShell } from './AppShell';
import { AuthProvider } from './auth/AuthProvider';
import { createAuthClient, type AuthClient } from './auth/authClient';
import { RequireAuth } from './auth/RequireAuth';
import { ChangePasswordPage } from './pages/ChangePasswordPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { NoteListPage } from './notes/NoteListPage';
import { NotePage } from './notes/NotePage';
import { NotesProvider } from './notes/NotesProvider';
import { createNotesClient, type NotesClient } from './notes/notesClient';

export interface Clients {
  auth: AuthClient;
  notes: NotesClient;
}

export function createRoutes({ auth, notes }: Clients): RouteObject[] {
  return [
    {
      path: '/',
      element: (
        <AuthProvider client={auth}>
          <NotesProvider client={notes}>
            <AppShell />
          </NotesProvider>
        </AuthProvider>
      ),
      children: [
        { path: 'login', element: <LoginPage /> },
        {
          element: <RequireAuth />,
          children: [
            { index: true, element: <Navigate to="/inbox" replace /> },
            { path: 'inbox', element: <NoteListPage view="active" /> },
            { path: 'archive', element: <NoteListPage view="archived" /> },
            { path: 'trash', element: <NoteListPage view="trash" /> },
            { path: 'notes/:id', element: <NotePage /> },
            { path: 'account/password', element: <ChangePasswordPage /> },
          ],
        },
        { path: '*', element: <NotFoundPage /> },
      ],
    },
  ];
}

/** The real clients share one in-memory CSRF token store, so a refresh made by one is seen by the other. */
function createClients(): Clients {
  const csrf = createCsrfStore();
  return { auth: createAuthClient(undefined, csrf), notes: createNotesClient(undefined, csrf) };
}

export const createRouter = () => createBrowserRouter(createRoutes(createClients()));

const unreachableNotes: NotesClient = (() => {
  const refuse = () => Promise.resolve({ ok: false, failure: { kind: 'network' } } as const);
  return { list: refuse, get: refuse, create: refuse, update: refuse, archive: refuse, trash: refuse, restore: refuse, purge: refuse };
})();

export const createTestRouter = (initialEntries: string[], auth: AuthClient, notes: NotesClient = unreachableNotes) =>
  createMemoryRouter(createRoutes({ auth, notes }), { initialEntries });
