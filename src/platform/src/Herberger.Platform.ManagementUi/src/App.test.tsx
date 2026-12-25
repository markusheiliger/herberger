import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page, type FakeRoute } from './test/fakeApi';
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

test('a denied member sees pending, failed and successful sign-out feedback', async () => {
  const pending = Promise.withResolvers<void>();
  const routes: FakeRoute[] = [
    { path: '/me', status: 403 },
    { method: 'POST', path: '/auth/sign-out', status: 503, delay: pending.promise },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Sign out' }));
  expect(screen.getByRole('button', { name: 'Signing out…' })).toHaveAttribute('aria-busy', 'true');
  pending.resolve();
  expect(await screen.findByText(/Something went wrong. Try again/)).toBeInTheDocument();
  routes.push({ method: 'POST', path: '/auth/sign-out', status: 204 });
  await user.click(screen.getByRole('button', { name: 'Sign out' }));
  expect(await screen.findByText('You are signed out.')).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
});

test.each(['initial load', 'sign-in'])('a failed session check after %s can be retried', async (when) => {
  const routes: FakeRoute[] = [
    { path: '/me', status: when === 'sign-in' ? 401 : 503 },
    { path: '/teams', body: page([]) },
    { method: 'POST', path: '/auth/sign-in', status: 204 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  if (when === 'sign-in') {
    await screen.findByRole('heading', { name: 'Sign in' });
    routes.push({ path: '/me', status: 503 });
    await user.type(screen.getByLabelText('Email address'), 'ada@example.org');
    await user.type(screen.getByLabelText('Password'), 'test password');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
  }
  await screen.findByRole('heading', { name: 'Session unavailable' });
  routes.push({ path: '/me', body: administrator });
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('heading', { name: 'Teams' })).toBeInTheDocument();
  expect(calls.filter((call) => call.path === '/auth/sign-in')).toHaveLength(when === 'sign-in' ? 1 : 0);
});
