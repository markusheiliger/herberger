import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { fakeApi } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test('activating an invitation sets the password with the link token', async () => {
  const calls = fakeApi([
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    { method: 'POST', path: '/auth/invitations/abc/activate', status: 204 },
  ]);
  const user = userEvent.setup();
  renderApp('/invitations/abc');
  await user.type(await screen.findByLabelText(/^New password/), 'a long enough password');
  await user.type(screen.getByLabelText('Repeat the new password'), 'a long enough password');
  await user.click(screen.getByRole('button', { name: 'Activate account' }));
  expect(await screen.findByText(/Your account is active\. /)).toBeInTheDocument();
  expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ password: 'a long enough password' });
});

test('different passwords are caught before sending', async () => {
  const calls = fakeApi([{ path: '/me', status: 401, body: { title: 'Sign in', status: 401 } }]);
  const user = userEvent.setup();
  renderApp('/invitations/abc');
  await user.type(await screen.findByLabelText(/^New password/), 'a long enough password');
  await user.type(screen.getByLabelText('Repeat the new password'), 'another password');
  await user.click(screen.getByRole('button', { name: 'Activate account' }));
  expect(await screen.findByText(/The passwords are different/)).toBeInTheDocument();
  expect(calls.some((c) => c.method === 'POST')).toBe(false);
});

test('a used invitation link explains what to do', async () => {
  fakeApi([
    { path: '/me', status: 401, body: { title: 'Sign in', status: 401 } },
    {
      method: 'POST',
      path: '/auth/invitations/used/activate',
      status: 404,
      body: {
        title: 'Link not valid',
        status: 404,
        detail: 'This link is no longer valid. Ask an administrator to invite you again.',
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/invitations/used');
  await user.type(await screen.findByLabelText(/^New password/), 'a long enough password');
  await user.type(screen.getByLabelText('Repeat the new password'), 'a long enough password');
  await user.click(screen.getByRole('button', { name: 'Activate account' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Ask an administrator to invite you again');
});
