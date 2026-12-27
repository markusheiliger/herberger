import { act, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { deferred, fakeApi } from '../../test/fakeApi';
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
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('Your account is active.');
  expect(screen.getByRole('link', { name: 'Sign in' })).toHaveFocus();
  expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ password: 'a long enough password' });
});

test('a lost activation response offers sign-in before requesting another invitation', async () => {
  const calls = fakeApi([
    { path: '/me', status: 401 },
    { method: 'POST', path: '/auth/invitations/abc/activate', failure: 'transport' },
  ]);
  const user = userEvent.setup();
  renderApp('/invitations/abc');
  await user.type(await screen.findByLabelText(/^New password/), 'a long enough password');
  await user.type(screen.getByLabelText('Repeat the new password'), 'a long enough password');
  await user.keyboard('{Enter}');

  const signIn = await screen.findByRole('link', { name: 'Try signing in' });
  expect(signIn).toHaveAttribute('href', '/sign-in');
  expect(screen.getByText(/with the password you just submitted.*ask a club administrator/)).toBeVisible();
  expect(screen.queryByText(/Your account is active/)).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Activate account' })).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test('confirmed activation leaves focus alone when the member moved outside the form', async () => {
  const response = deferred();
  fakeApi([
    { path: '/me', status: 401 },
    { method: 'POST', path: '/auth/invitations/abc/activate', status: 204, delay: response.promise },
  ]);
  const user = userEvent.setup();
  renderApp('/invitations/abc');
  await user.type(await screen.findByLabelText(/^New password/), 'a long enough password');
  await user.type(screen.getByLabelText('Repeat the new password'), 'a long enough password');
  await user.keyboard('{Enter}');
  await user.tab({ shift: true });
  await user.tab({ shift: true });
  const skip = screen.getByRole('link', { name: 'Skip to main content' });
  expect(skip).toHaveFocus();
  await act(async () => response.resolve());
  expect(await screen.findByRole('link', { name: 'Sign in' })).toBeVisible();
  expect(skip).toHaveFocus();
});

test('each rejected activation announces the password mismatch and focuses confirmation', async () => {
  const calls = fakeApi([
    { path: '/me', status: 401 },
    { method: 'POST', path: '/auth/invitations/abc/activate', status: 204 },
  ]);
  const user = userEvent.setup();
  renderApp('/invitations/abc');
  const password = await screen.findByLabelText(/^New password/);
  const confirmation = screen.getByLabelText('Repeat the new password');
  await user.type(password, 'a long enough password');
  await user.type(confirmation, 'another password');
  await user.tab();
  expect(screen.getByRole('button', { name: 'Activate account' })).toHaveFocus();
  const correction = 'The passwords are different. Type the same password in both fields.';
  await user.keyboard('{Enter}');
  const alert = screen.getByRole('alert');
  expect(alert).toHaveAttribute('aria-live', 'assertive');
  const firstNotice = within(alert).getByText(correction);
  expect(confirmation).toHaveFocus();
  expect(confirmation).toHaveAccessibleDescription(correction);
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  await user.keyboard('{Enter}');
  expect(firstNotice).not.toBeInTheDocument();
  expect(within(alert).getByText(correction)).toBeVisible();
  expect(confirmation).toHaveFocus();
  expect(confirmation).toHaveAccessibleDescription(correction);
  expect(password).toHaveValue('a long enough password');
  expect(confirmation).toHaveValue('another password');
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  await user.clear(confirmation);
  expect(confirmation).toHaveAccessibleDescription(correction);
  await user.type(confirmation, 'a long enough password');
  expect(confirmation).toHaveFocus();
  expect(confirmation).not.toHaveAttribute('aria-describedby');
  expect(confirmation).toHaveAttribute('aria-invalid', 'false');
  expect(screen.queryAllByText(correction)).toHaveLength(0);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(0);

  await user.tab();
  await user.keyboard('{Enter}');
  expect(await screen.findByText(/Your account is active/)).toBeVisible();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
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
