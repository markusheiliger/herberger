import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import type { FakeRoute } from './test/fakeApi';
import { administrator, fakeApi, page } from './test/fakeApi';
import { renderApp } from './test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test('a signed-out visitor is sent to sign-in', async () => {
  fakeApi([{ path: '/me', status: 401, body: { title: 'Sign in', status: 401 } }]);
  renderApp('/members');
  expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
});

test.each([
  { status: 503, body: { title: 'Unavailable', status: 503 } },
  { status: 200, body: { unexpected: true } },
])('a $status session failure stays on the requested page and can be retried', async (response) => {
  const routes: FakeRoute[] = [
    { path: '/me', ...response },
    { path: '/members', body: page([]) },
  ];
  fakeApi(routes);
  renderApp('/members');
  expect(await screen.findByRole('heading', { name: 'Session unavailable' })).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();

  routes.push({ path: '/me', body: administrator });
  await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('heading', { name: 'Members' })).toBeInTheDocument();
});

test('sign-out shows pending feedback, retains the session on failure and confirms a successful retry', async () => {
  let finishFailure!: () => void;
  const failure = new Promise<void>((resolve) => {
    finishFailure = resolve;
  });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    {
      path: '/auth/sign-out',
      method: 'POST',
      status: 503,
      body: { title: 'Unavailable', status: 503, detail: 'Sign-out is unavailable. Try again.' },
      delay: failure,
    },
  ];
  fakeApi(routes);
  renderApp('/members');
  await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
  const pending = screen.getByRole('button', { name: 'Signing out…' });
  expect(pending).toHaveAttribute('aria-disabled', 'true');
  expect(pending).toHaveAttribute('aria-busy', 'true');
  finishFailure();
  expect(await screen.findByText('Sign-out is unavailable. Try again.')).toHaveAttribute('role', 'alert');
  expect(screen.getByText(/Signed in as Ada Admin/)).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Members' })).toBeInTheDocument();

  routes.push({ path: '/auth/sign-out', method: 'POST', status: 204 });
  await userEvent.click(screen.getByRole('button', { name: 'Retry sign-out' }));
  expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  expect(screen.getByText('You signed out.')).toHaveAttribute('role', 'status');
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
