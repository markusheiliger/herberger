import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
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

test('an unavailable session can be checked again without appearing signed out', async () => {
  fakeApi([{ path: '/me', status: 503 }]);
  const user = userEvent.setup();
  renderApp('/members');
  const heading = await screen.findByRole('heading', { name: 'Session unavailable' });
  expect(heading).toHaveFocus();
  expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  await user.click(screen.getByRole('button', { name: 'Check session again' }));
  expect(await screen.findByRole('heading', { name: 'Members' })).toHaveFocus();
});
