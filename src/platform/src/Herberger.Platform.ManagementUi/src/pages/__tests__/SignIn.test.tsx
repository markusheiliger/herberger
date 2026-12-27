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
  fakeApi([
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    { method: 'POST', path: '/auth/sign-in', status: 204, delay },
    { path: '/members', body: page([]) },
  ]);
  const user = userEvent.setup();
  renderApp('/sign-in');

  await user.type(await screen.findByLabelText('Email address'), administrator.email);
  const password = screen.getByLabelText('Password');
  await user.type(password, 'correct horse battery');
  await user.keyboard('{Enter}');

  const pending = await screen.findByRole('button', { name: /Signing in/ });
  expect(pending).toHaveAttribute('aria-busy', 'true');
  expect(password).toHaveFocus();
  expect(screen.getByText('Signing in…', { selector: '[aria-live="polite"]' })).toBeInTheDocument();

  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  release();
  expect(await screen.findByRole('heading', { level: 1, name: 'Members' })).toBeInTheDocument();
  expect(screen.queryByText('Signing in…', { selector: '[aria-live="polite"]' })).not.toBeInTheDocument();
});

test.each([
  ['email', 'Email address', 'Enter your email address.'],
  ['password', 'Password', 'Enter your password.'],
])('sign-in announces and associates the %s correction', async (field, label, correction) => {
  fakeApi([
    { path: '/me', status: 401 },
    {
      method: 'POST',
      path: '/auth/sign-in',
      status: 400,
      body: { title: 'Validation failed', errors: { [field]: [correction] } },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/sign-in');
  const email = await screen.findByLabelText('Email address');
  const password = screen.getByLabelText('Password');
  await user.type(email, 'ada@example.org');
  await user.type(password, 'entered password{Enter}');

  await vi.waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent(correction));
  const invalid = screen.getByLabelText(label);
  expect(invalid).toHaveAttribute('aria-invalid', 'true');
  expect(invalid).toHaveAccessibleDescription(correction);
  expect(email).toHaveValue('ada@example.org');
  expect(password).toHaveValue('entered password');
});

test('a wrong password is announced as an account-neutral error', async () => {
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
  expect(screen.getByLabelText('Email address')).not.toHaveAttribute('aria-invalid', 'true');
  expect(screen.getByLabelText('Password')).not.toHaveAttribute('aria-invalid', 'true');
});

test('a failed sign-out is announced without discarding the live session', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    {
      method: 'POST',
      path: '/auth/sign-out',
      status: 503,
      body: { title: 'Sign-out failed', status: 503, detail: 'Could not sign out. Try again.' },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');

  await user.click(await screen.findByRole('button', { name: 'Sign out' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Could not sign out. Try again.');
  expect(screen.getByRole('navigation', { name: 'Administration' })).toBeInTheDocument();
});
