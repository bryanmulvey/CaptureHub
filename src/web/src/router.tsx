import { createBrowserRouter, createMemoryRouter, type RouteObject } from 'react-router';
import { AppShell } from './AppShell';
import { NotFoundPage } from './pages/NotFoundPage';
import { StartPage } from './pages/StartPage';

export const routes: RouteObject[] = [
  {
    path: '/',
    element: <AppShell />,
    children: [
      { index: true, element: <StartPage /> },
      { path: '*', element: <NotFoundPage /> },
    ],
  },
];

export const createRouter = () => createBrowserRouter(routes);

export const createTestRouter = (initialEntries: string[]) => createMemoryRouter(routes, { initialEntries });
