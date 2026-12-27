import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { deferred, fakeApi } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test.each([
  ['', 'Enter your email address.'],
  ['not-an-address', 'Enter a valid email address, for example coach@example.org.'],
])('a keyboard submission with invalid email %j is blocked until corrected', async (address, correction) => {
  const calls = fakeApi([{ method: 'POST', path: '/auth/recovery', status: 202 }]);
  const requests = () => calls.filter(({ method }) => method === 'POST');
  const user = userEvent.setup();
  renderApp('/recovery');
  const email = await screen.findByLabelText('Email address');
  email.focus();
  if (address === '') {
    await user.tab();
    expect(screen.getByRole('button', { name: 'Send reset link' })).toHaveFocus();
  } else {
    await user.type(email, address);
  }
  await user.keyboard('{Enter}');

  expect(email).toHaveFocus();
  expect(email).toHaveAttribute('aria-invalid', 'true');
  expect(email).toHaveAccessibleDescription(correction);
  expect(screen.getByRole('alert')).toHaveTextContent(correction);
  expect(screen.getByRole('alert')).toHaveAttribute('aria-live', 'assertive');
  expect(requests()).toHaveLength(0);

  if (address !== '') await user.clear(email);
  await user.type(email, 'member@example.org{Enter}');

  expect(
    await screen.findByText(/If an active account uses this address, a password reset email is queued/),
  ).toBeVisible();
  expect(requests()).toEqual([
    expect.objectContaining({ path: '/auth/recovery', body: { email: 'member@example.org' } }),
  ]);
});

test.each([false, true])(
  'an accepted recovery request remains account-neutral and respects focus (moved away: %s)',
  async (movedAway) => {
    const response = deferred();
    fakeApi([{ method: 'POST', path: '/auth/recovery', status: 202, delay: response.promise }]);
    const user = userEvent.setup();
    renderApp('/recovery');
    await user.type(await screen.findByLabelText('Email address'), 'member@example.org');
    await user.tab();
    await user.keyboard('{Enter}');
    const signIn = screen.getByRole('link', { name: 'Back to sign in' });
    if (movedAway) {
      screen.getByRole('link', { name: 'Skip to main content' }).focus();
    }
    const before = document.activeElement;
    response.resolve();

    expect(await screen.findByRole('status')).toHaveTextContent('Reset link request accepted.');
    expect(screen.getByText(/If an active account uses this address, a password reset email is queued/)).toBeVisible();
    await waitFor(() => expect(movedAway ? before : signIn).toHaveFocus());
  },
);

test('a lost reset link response suggests checking the inbox without replaying the request', async () => {
  const calls = fakeApi([{ method: 'POST', path: '/auth/recovery', failure: 'transport' }]);
  const user = userEvent.setup();
  renderApp('/recovery');
  await user.type(await screen.findByLabelText('Email address'), 'member@example.org');
  await user.keyboard('{Enter}');

  expect(await screen.findByRole('alert')).toHaveTextContent('Check your inbox before requesting another link.');
  expect(screen.getByRole('button', { name: 'Request another reset link' })).toBeVisible();
  expect(screen.queryByText(/email is queued/)).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test('each rejected password reset announces the mismatch and focuses confirmation', async () => {
  const calls = fakeApi([
    { path: '/me', status: 401 },
    { method: 'POST', path: '/auth/recovery/abc', status: 204 },
  ]);
  const user = userEvent.setup();
  renderApp('/recovery/abc');
  const password = await screen.findByLabelText(/^New password/);
  const confirmation = screen.getByLabelText('Repeat the new password');
  await user.type(password, 'a long enough password');
  await user.type(confirmation, 'another password');
  await user.tab({ shift: true });
  expect(password).toHaveFocus();
  const correction = 'The passwords are different. Type the same password in both fields.';
  await user.keyboard('{Enter}');
  const alert = screen.getByRole('alert');
  expect(alert).toHaveAttribute('aria-live', 'assertive');
  const firstNotice = within(alert).getByText(correction);
  expect(confirmation).toHaveFocus();
  expect(confirmation).toHaveAccessibleDescription(correction);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(0);

  await user.keyboard('{Enter}');
  expect(firstNotice).not.toBeInTheDocument();
  expect(within(alert).getByText(correction)).toBeVisible();
  expect(confirmation).toHaveFocus();
  expect(confirmation).toHaveAccessibleDescription(correction);
  expect(password).toHaveValue('a long enough password');
  expect(confirmation).toHaveValue('another password');
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(0);

  await user.clear(password);
  await user.type(password, 'another password');
  expect(password).toHaveFocus();
  expect(confirmation).not.toHaveAttribute('aria-describedby');
  expect(confirmation).toHaveAttribute('aria-invalid', 'false');
  expect(screen.queryAllByText(correction)).toHaveLength(0);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(0);

  await user.keyboard('{Enter}');
  expect(await screen.findByText(/Your password is changed/)).toBeVisible();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test.each([
  ['/invitations/abc', '/auth/invitations/abc/activate'],
  ['/recovery/abc', '/auth/recovery/abc'],
])('a password rejected on %s announces and retires the correction', async (page, endpoint) => {
  const correction = 'Choose a password with at least 12 characters.';
  const calls = fakeApi([
    { path: '/me', status: 401 },
    {
      method: 'POST',
      path: endpoint,
      status: 400,
      body: { title: 'Validation failed', errors: { password: [correction] } },
    },
  ]);
  const user = userEvent.setup();
  renderApp(page);
  const password = await screen.findByLabelText(/^New password/);
  const confirmation = screen.getByLabelText('Repeat the new password');
  await user.type(password, 'short');
  await user.type(confirmation, 'short{Enter}');

  await vi.waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent(correction));
  expect(password).toHaveAttribute('aria-invalid', 'true');
  expect(password).toHaveAccessibleDescription(expect.stringContaining(correction));
  expect(password).toHaveValue('short');
  expect(confirmation).toHaveValue('short');

  await user.type(confirmation, 'er{Enter}');
  expect(confirmation).toHaveAttribute('aria-invalid', 'true');
  await user.keyboard('{Backspace}{Backspace}');
  expect(confirmation).toHaveAttribute('aria-invalid', 'false');
  expect(password).toHaveAccessibleDescription(expect.stringContaining(correction));

  await user.type(password, 'er');
  expect(password).toHaveFocus();
  expect(password).toHaveAttribute('aria-invalid', 'false');
  expect(password).toHaveAccessibleDescription('Use at least 12 characters. A few unrelated words work well.');
  expect(screen.queryAllByText(correction)).toHaveLength(0);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test.each([
  ['/invitations/abc', '/auth/invitations/abc/activate'],
  ['/recovery/abc', '/auth/recovery/abc'],
])(
  'a delayed password rejection on %s announces a result without marking the new draft invalid',
  async (page, endpoint) => {
    const response = deferred();
    const correction = 'Choose a password with at least 12 characters.';
    const calls = fakeApi([
      { path: '/me', status: 401 },
      {
        method: 'POST',
        path: endpoint,
        status: 400,
        delay: response.promise,
        body: { title: 'Validation failed', errors: { password: [correction] } },
      },
    ]);
    const user = userEvent.setup();
    renderApp(page);
    const password = await screen.findByLabelText(/^New password/);
    const confirmation = screen.getByLabelText('Repeat the new password');
    await user.type(password, 'short');
    await user.type(confirmation, 'short{Enter}');
    expect(screen.getByRole('button', { name: /Saving/ })).toHaveAttribute('aria-busy', 'true');
    await user.type(password, ' changed');
    await act(async () => response.resolve());

    expect(password).toHaveFocus();
    expect(password).toHaveAttribute('aria-invalid', 'false');
    expect(password).toHaveAccessibleDescription('Use at least 12 characters. A few unrelated words work well.');
    expect(confirmation).not.toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByRole('button', { name: /Saving/ })).not.toBeInTheDocument();
    const alert = screen.getByRole('alert');
    expect(alert).toHaveAttribute('aria-live', 'assertive');
    expect(alert).toHaveTextContent(/^The earlier submission was rejected\. Review and submit the current draft\.$/);
    expect(screen.queryAllByText(correction)).toHaveLength(0);
    expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
  },
);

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
    expect(screen.getByRole('status')).toHaveTextContent('Your password is changed.');
    expect(screen.getByText(/You are signed out everywhere/)).toBeVisible();
  }
  expect(screen.queryByRole('button', { name: 'Change password' })).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});
