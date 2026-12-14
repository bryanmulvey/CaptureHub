import { render, screen } from '@testing-library/react';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it } from 'vitest';
import { createTestRouter } from './router';

describe('routing shell', () => {
  it('renders the start page with a skip link and a main landmark', () => {
    render(<RouterProvider router={createTestRouter(['/'])} />);
    expect(screen.getByRole('heading', { level: 1, name: 'Capture Hub' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Skip to content' })).toHaveAttribute('href', '#main');
    expect(screen.getByRole('main')).toBeInTheDocument();
  });

  it('renders a not-found page with a way back for unknown client routes', () => {
    render(<RouterProvider router={createTestRouter(['/nope/nothing'])} />);
    expect(screen.getByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Back to start' })).toHaveAttribute('href', '/');
  });
});
