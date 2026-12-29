import { act, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test('signing in shows pending feedback, then opens administration', async () => {
  let release: () => void = () => undefined;
  const delay = new Promise<void>((resolve) => {
    release = resolve;
  });
  let signedIn = false;
  fakeApi([
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    { method: 'POST', path: '/auth/sign-in', status: 204, delay },
    { path: '/members', body: page([]) },
  ]);
  const user = userEvent.setup();
  renderApp('/sign-in');

  await user.type(await screen.findByLabelText('Email address'), administrator.email);
  await user.type(screen.getByLabelText('Password'), 'correct horse battery');
  await user.keyboard('{Enter}');

  const pending = await screen.findByRole('button', { name: /Signing in/ });
  expect(pending).toHaveAttribute('aria-busy', 'true');

  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  signedIn = true;
  release();
  expect(await screen.findByRole('heading', { level: 1, name: 'Members' })).toBeInTheDocument();
  expect(signedIn).toBe(true);
});

test('a wrong password is announced as an error', async () => {
  fakeApi([
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    {
      method: 'POST',
      path: '/auth/sign-in',
      status: 401,
      body: {
        title: 'Sign-in failed',
        status: 401,
        detail: 'The email address or password is wrong. Check both and try again.',
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/sign-in');
  await user.type(await screen.findByLabelText('Email address'), 'x@example.org');
  await user.type(screen.getByLabelText('Password'), 'wrong password here');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('The email address or password is wrong');
});

test('a late anonymous session check does not undo a coach sign-in', async () => {
  const initialCheck = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', status: 401, body: { title: 'Sign in' }, delay: initialCheck.promise },
    {
      method: 'POST',
      path: '/auth/sign-in',
      status: 204,
      reply: () => {
        routes.push({ path: '/me', status: 403, body: { title: 'No permission', contact: 'Ada Admin' } });
      },
    },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/sign-in');
  await user.type(screen.getByLabelText('Email address'), 'coach@example.org');
  await user.type(screen.getByLabelText('Password'), 'correct horse battery');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
  expect(await screen.findByRole('heading', { name: 'No permission' })).toBeVisible();

  await act(async () => initialCheck.resolve());
  expect(screen.getByRole('heading', { name: 'No permission' })).toBeVisible();
  expect(screen.getByText(/Ask Ada Admin/)).toBeVisible();
});

test.each([true, false])('a lost sign-in response checks the current session (available: %s)', async (available) => {
  const routes: FakeRoute[] = [
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    {
      method: 'POST',
      path: '/auth/sign-in',
      reply: () => {
        routes.push(
          available
            ? { path: '/me', body: administrator }
            : { path: '/me', status: 503, body: { title: 'Unavailable' } },
        );
        throw new TypeError('Response lost');
      },
    },
    { path: '/members', body: page([]) },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/sign-in');
  await user.type(await screen.findByLabelText('Email address'), administrator.email);
  await user.type(screen.getByLabelText('Password'), 'correct horse battery');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
  if (available) {
    expect(await screen.findByRole('heading', { name: 'Members', level: 1 })).toBeVisible();
  } else {
    expect(await screen.findByText(/Sign-in could not be confirmed/)).toBeVisible();
    expect(screen.getByRole('heading', { name: 'Sign in', level: 1 })).toBeVisible();
  }
  expect(calls.slice(0, 3).map(({ method, path }) => [method, path])).toEqual([
    ['GET', '/me'],
    ['POST', '/auth/sign-in'],
    ['GET', '/me'],
  ]);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test('a lost recovery request preserves account privacy and does not replay or look up the address', async () => {
  const calls = fakeApi([
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    {
      method: 'POST',
      path: '/auth/recovery',
      reply: () => {
        throw new TypeError('Response lost');
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/recovery');
  await user.type(await screen.findByLabelText('Email address'), administrator.email);
  await user.click(screen.getByRole('button', { name: 'Send reset link' }));
  expect(
    await screen.findByText(/If an account uses this address, check its email before requesting another link/),
  ).toBeVisible();
  expect(calls.map(({ method, path }) => [method, path])).toEqual([
    ['GET', '/me'],
    ['POST', '/auth/recovery'],
  ]);
});
