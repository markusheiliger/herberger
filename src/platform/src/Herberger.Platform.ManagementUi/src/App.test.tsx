import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page } from './test/fakeApi';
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

async function keyboardSignOut(user: ReturnType<typeof userEvent.setup>) {
  const button = await screen.findByRole('button', { name: 'Sign out' });
  for (let tab = 0; tab < 20 && document.activeElement !== button; tab++) {
    await user.tab();
  }
  expect(button).toHaveFocus();
  await user.keyboard('{Enter}');
}

test.each([
  ['/missing', 'Page not found'],
  ['/recovery', 'Reset your password'],
  ['/recovery/test-token', 'Choose a new password'],
  ['/invitations/test-token', 'Activate your account'],
])('signing out from %s announces the result and moves keyboard focus to it', async (path, title) => {
  const response = deferred();
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/auth/sign-out', method: 'POST', status: 204, delay: response.promise },
  ]);
  renderApp(path);

  await keyboardSignOut(userEvent.setup());
  const pending = screen.getByRole('button', { name: 'Signing out…', busy: true });
  expect(pending).toHaveFocus();
  expect(screen.queryByText('You are signed out.')).not.toBeInTheDocument();

  response.resolve();
  const result = await screen.findByText('You are signed out.');
  expect(result).toBeVisible();
  expect(result.closest('[role="status"]')).not.toBeNull();
  expect(result).toHaveFocus();
  expect(screen.getByRole('heading', { level: 1, name: title })).toBeVisible();
  expect(screen.queryByRole('navigation', { name: 'Administration' })).not.toBeInTheDocument();
});

test('signing out from a protected page moves keyboard focus to sign-in', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    { path: '/auth/sign-out', method: 'POST', status: 204 },
  ]);
  renderApp('/members');

  await keyboardSignOut(userEvent.setup());
  expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toHaveFocus();
});

test('an unconfirmed sign-out keeps the action available and explains how to retry', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/auth/sign-out', method: 'POST', status: 503, body: { title: 'Unavailable', status: 503 } },
  ]);
  renderApp('/recovery');

  await keyboardSignOut(userEvent.setup());
  const error = await screen.findByText('Your session is still signed in. Sign out again to end it.');
  expect(error).toHaveAttribute('role', 'alert');
  expect(screen.getByRole('button', { name: 'Sign out' })).toHaveFocus();
  expect(screen.queryByText('You are signed out.')).not.toBeInTheDocument();
});
