import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { fakeApi } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test('an accepted recovery request does not confirm an account or email delivery', async () => {
  fakeApi([{ method: 'POST', path: '/auth/recovery', status: 202 }]);
  const user = userEvent.setup();
  renderApp('/recovery');
  await user.type(await screen.findByLabelText('Email address'), 'member@example.org');
  await user.click(screen.getByRole('button', { name: 'Send reset link' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Reset link request accepted.');
  expect(screen.getByText(/If an active account uses this address, a password reset email is queued/)).toBeVisible();
});

test.each([false, true])('a submitted password reset provides a sign-in continuation (lost: %s)', async (lost) => {
  const calls = fakeApi([
    { path: '/me', status: 401 },
    { method: 'POST', path: '/auth/recovery/abc', status: lost ? 504 : 204 },
  ]);
  const user = userEvent.setup();
  renderApp('/recovery/abc');
  await user.type(await screen.findByLabelText(/^New password/), 'a long enough password');
  await user.type(screen.getByLabelText('Repeat the new password'), 'a long enough password');
  await user.keyboard('{Enter}');

  const signIn = await screen.findByRole('link', { name: lost ? 'Try signing in' : 'Sign in' });
  expect(signIn).toHaveFocus();
  expect(signIn).toHaveAttribute('href', '/sign-in');
  if (lost) {
    expect(screen.getByText(/with the password you just submitted.*request a new password reset link/)).toBeVisible();
    expect(screen.queryByText(/Your password is changed/)).not.toBeInTheDocument();
  } else {
    expect(screen.getByText(/Your password is changed and you are signed out everywhere/)).toBeVisible();
  }
  expect(screen.queryByRole('button', { name: 'Change password' })).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});
