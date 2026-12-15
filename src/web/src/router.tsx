import { createBrowserRouter, createMemoryRouter, Navigate, type RouteObject } from 'react-router';
import { createCsrfStore } from './api/csrf';
import { AppShell } from './AppShell';
import { AuthProvider } from './auth/AuthProvider';
import { createAuthClient, type AuthClient } from './auth/authClient';
import { RequireAuth } from './auth/RequireAuth';
import { CapturePage } from './capture/CapturePage';
import { CaptureProvider } from './capture/CaptureProvider';
import { createCaptureClient, type CaptureClient } from './capture/captureClient';
import { ChangePasswordPage } from './pages/ChangePasswordPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { NoteListPage } from './notes/NoteListPage';
import { NotePage } from './notes/NotePage';
import { NotesProvider } from './notes/NotesProvider';
import { createNotesClient, type NotesClient } from './notes/notesClient';
import { TagsPage } from './tags/TagsPage';
import { TagsProvider } from './tags/TagsProvider';
import { createTagsClient, type TagsClient } from './tags/tagsClient';

export interface Clients {
  auth: AuthClient;
  notes: NotesClient;
  tags: TagsClient;
  capture: CaptureClient;
}

export function createRoutes({ auth, notes, tags, capture }: Clients): RouteObject[] {
  return [
    {
      path: '/',
      element: (
        <AuthProvider client={auth}>
          <NotesProvider client={notes}>
            <TagsProvider client={tags}>
              <CaptureProvider client={capture}>
                <AppShell />
              </CaptureProvider>
            </TagsProvider>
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
            { path: 'capture', element: <CapturePage /> },
            { path: 'tags', element: <TagsPage /> },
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
  return {
    auth: createAuthClient(undefined, csrf),
    notes: createNotesClient(undefined, csrf),
    tags: createTagsClient(undefined, csrf),
    capture: createCaptureClient(undefined, csrf),
  };
}

export const createRouter = () => createBrowserRouter(createRoutes(createClients()));

const unreachableNotes: NotesClient = (() => {
  const refuse = () => Promise.resolve({ ok: false, failure: { kind: 'network' } } as const);
  return { list: refuse, get: refuse, create: refuse, update: refuse, archive: refuse, trash: refuse, restore: refuse, purge: refuse };
})();

const unreachableTags: TagsClient = (() => {
  const refuse = () => Promise.resolve({ ok: false, failure: { kind: 'network' } } as const);
  return { listAll: refuse, create: refuse, update: refuse, remove: refuse };
})();

const unreachableCapture: CaptureClient = {
  capture: () => Promise.resolve({ ok: false, failure: { kind: 'network' } } as const),
};

export const createTestRouter = (
  initialEntries: string[],
  auth: AuthClient,
  notes: NotesClient = unreachableNotes,
  tags: TagsClient = unreachableTags,
  capture: CaptureClient = unreachableCapture,
) => createMemoryRouter(createRoutes({ auth, notes, tags, capture }), { initialEntries });
