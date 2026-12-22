import { screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from './test/fakeApi';
import { renderApp } from './test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test('a signed-out visitor is sent to sign-in', async () => {
  fakeApi([{ path: '/me', status: 401, body: { title: 'Sign in', status: 401 } }]);
  renderApp('/members');
  expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
});

test('the skip link is the first focusable element and the menu offers administration only', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  renderApp('/members');
  await screen.findByRole('heading', { level: 1, name: 'Members' });
  const focusable = document.querySelectorAll('a[href], button');
  expect(focusable[0]).toHaveTextContent('Skip to main content');
  const nav = screen.getByRole('navigation', { name: 'Administration' });
  const labels = [...nav.querySelectorAll('a')].map((a) => a.textContent);
  expect(labels).toEqual([
    'Members',
    'Teams',
    'Media',
    'Processing',
    'Staff Managers',
    'Email deliveries',
    'Access denials',
    'Settings',
  ]);
  expect(nav.textContent).not.toMatch(/match|video|analysis|presentation/i);
  await waitFor(() => expect(document.title).toBe('Members – Herberger club administration'));
});

test('a coach who signs in sees no permission and the administrator to ask', async () => {
  fakeApi([
    {
      path: '/me',
      status: 403,
      body: { title: 'No permission', status: 403, detail: 'Ask Ada Admin.', contact: 'Ada Admin' },
    },
  ]);
  renderApp('/teams');
  expect(await screen.findByRole('heading', { level: 1, name: 'No permission' })).toBeInTheDocument();
  expect(screen.getByText(/Ask Ada Admin, one of the club’s administrators/)).toBeInTheDocument();
});

test('an unknown address says what to do', async () => {
  fakeApi([{ path: '/me', body: administrator }]);
  renderApp('/matches');
  expect(await screen.findByRole('heading', { level: 1, name: 'Page not found' })).toBeInTheDocument();
});
