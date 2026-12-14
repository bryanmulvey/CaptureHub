import { createBrowserRouter, createMemoryRouter, type RouteObject } from 'react-router';
import { AppShell } from './AppShell';
import { AuthProvider } from './auth/AuthProvider';
import { createAuthClient, type AuthClient } from './auth/authClient';
import { RequireAuth } from './auth/RequireAuth';
import { ChangePasswordPage } from './pages/ChangePasswordPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { StartPage } from './pages/StartPage';

export function createRoutes(client: AuthClient): RouteObject[] {
  return [
    {
      path: '/',
      element: (
        <AuthProvider client={client}>
          <AppShell />
        </AuthProvider>
      ),
      children: [
        { path: 'login', element: <LoginPage /> },
        {
          element: <RequireAuth />,
          children: [
            { index: true, element: <StartPage /> },
            { path: 'account/password', element: <ChangePasswordPage /> },
          ],
        },
        { path: '*', element: <NotFoundPage /> },
      ],
    },
  ];
}

export const createRouter = () => createBrowserRouter(createRoutes(createAuthClient()));

export const createTestRouter = (initialEntries: string[], client: AuthClient) =>
  createMemoryRouter(createRoutes(client), { initialEntries });
