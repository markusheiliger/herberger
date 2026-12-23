import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.unstubAllGlobals();
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT';
});

const coach = {
  id: '00000000-0000-0000-0000-000000000002',
  email: 'cole@example.org',
  displayName: 'Cole Coach',
  isAdministrator: false,
  status: 'active',
  invitedAt: '2026-01-01T10:00:00Z',
  version: 3,
};

test('an empty list says how to add members', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  renderApp('/members');
  expect(await screen.findByText(/There are no members yet\. Invite someone/)).toBeInTheDocument();
});

test('inviting a member sends the antiforgery token and adds them to the list', async () => {
  document.cookie = 'XSRF-TOKEN=token-1';
  const invited = {
    ...coach,
    id: '00000000-0000-0000-0000-000000000003',
    email: 'new@example.org',
    displayName: 'New Member',
    status: 'invited',
    version: 1,
  };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach]) },
    { method: 'POST', path: '/members/invitations', status: 201, body: invited },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await screen.findByText('Cole Coach');
  await user.type(screen.getByLabelText('Email address'), 'new@example.org');
  await user.type(screen.getByLabelText('Name'), 'New Member');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Invitation to new@example.org is queued for delivery.');
  expect(screen.getByRole('cell', { name: 'New Member' })).toBeInTheDocument();
  const post = calls.find((c) => c.method === 'POST');
  expect(post?.headers['X-XSRF-TOKEN']).toBe('token-1');
  expect(post?.body).toEqual({ email: 'new@example.org', displayName: 'New Member', isAdministrator: false });
});

test('inviting a revoked member again reports queueing, not delivery', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([{ ...coach, status: 'revoked' }]) },
    { method: 'POST', path: `/members/${coach.id}/reinvite`, body: { ...coach, status: 'invited', version: 4 } },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Invite again Cole Coach' }));
  expect(await screen.findByRole('status')).toHaveTextContent('A new invitation to Cole Coach is queued for delivery.');
});

test('a field error is shown next to its field', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    {
      method: 'POST',
      path: '/members/invitations',
      status: 409,
      body: {
        title: 'Conflict',
        status: 409,
        detail: 'A member already uses this email address.',
        errors: { email: ['A member already uses this email address. Use another address.'] },
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.type(await screen.findByLabelText('Email address'), 'taken@example.org');
  await user.type(screen.getByLabelText('Name'), 'Someone');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));
  const field = await screen.findByLabelText('Email address');
  await vi.waitFor(() => expect(field).toHaveAttribute('aria-invalid', 'true'));
  expect(field).toHaveAccessibleDescription(/Use another address/);
});

test('revoking asks for confirmation with Cancel focused, then sends If-Match', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach]) },
    { method: 'POST', path: `/members/${coach.id}/revoke`, body: { ...coach, status: 'revoked', version: 4 } },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Revoke access for Cole Coach' }));

  const dialog = await screen.findByRole('dialog', { name: 'Revoke access', hidden: true });
  expect(within(dialog).getByText(/Revoke access for Cole Coach\?/)).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Cancel', hidden: true })).toHaveFocus();

  await user.click(within(dialog).getByRole('button', { name: 'Revoke access', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('Cole Coach’s access is revoked.');
  expect(screen.getByRole('cell', { name: 'Access revoked' })).toBeInTheDocument();
  expect(calls.find((c) => c.method === 'POST')?.headers['If-Match']).toBe('"3"');
});

const staleVersion = {
  title: 'Conflict',
  status: 409,
  staleVersion: true,
  detail: 'This item changed. Refresh it before trying again.',
};

test('a stale revocation needs keyboard refresh and a new confirmation of the current member', async () => {
  const path = `/members/${coach.id}/revoke`;
  const current = { ...coach, isAdministrator: true, version: 4 };
  const routes = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach]) },
    { path: `/members/${coach.id}`, body: current },
  ];
  const calls = fakeApi([...routes, { method: 'POST', path, status: 409, body: staleVersion }]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Revoke access for Cole Coach' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Revoke access', hidden: true }));
  await user.click(dialog.getByRole('button', { name: 'Revoke access', hidden: true }));
  expect(await dialog.findByRole('button', { name: 'Refresh member', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await dialog.findByText(/Administrator access: Yes/)).toHaveFocus();
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(1);

  const retry = fakeApi([...routes, { method: 'POST', path, body: { ...current, status: 'revoked', version: 5 } }]);
  await user.tab();
  await user.tab();
  expect(dialog.getByRole('button', { name: 'Revoke access', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('Cole Coach’s access is revoked.');
  expect(retry.find((call) => call.method === 'POST')?.headers['If-Match']).toBe('"4"');
});

test('refreshing a stale member change removes actions that no longer apply', async () => {
  const path = `/members/${coach.id}`;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach]) },
    { method: 'PATCH', path, status: 409, body: staleVersion },
    { path, body: { ...coach, status: 'revoked', version: 4 } },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Grant administrator access', hidden: true }));
  expect(dialog.getByRole('button', { name: 'Refresh member', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await dialog.findByText(/This member’s access is already revoked/)).toHaveFocus();
  expect(dialog.queryByRole('button', { name: 'Grant administrator access', hidden: true })).not.toBeInTheDocument();
  await user.tab();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('button', { name: 'Invite again Cole Coach' })).toBeInTheDocument();
  expect(calls.filter((call) => call.method === 'PATCH')).toHaveLength(1);
});

test('a pending member change blocks other rows without losing its feedback', async () => {
  const second = { ...coach, id: 'second-member', displayName: 'Second Coach', status: 'revoked' };
  let release: () => void = () => undefined;
  const delay = new Promise<void>((resolve) => {
    release = resolve;
  });
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach, second]) },
    {
      method: 'PATCH',
      path: `/members/${coach.id}`,
      body: { ...coach, isAdministrator: true },
      delay,
    },
    { method: 'POST', path: `/members/${second.id}/reinvite`, body: { ...second, status: 'invited' } },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  const grant = await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' });
  const reinvite = screen.getByRole('button', { name: 'Invite again Second Coach' });
  await user.click(grant);
  expect(grant).toHaveTextContent('Saving…');
  expect(reinvite).toBeDisabled();
  await user.click(reinvite);
  await user.click(grant);
  expect(grant).toHaveAttribute('aria-busy', 'true');
  expect(calls.filter((call) => call.method !== 'GET')).toHaveLength(1);
  release();
  expect(await screen.findByRole('status')).toHaveTextContent('Cole Coach now has administrator access.');
  expect(reinvite).toBeEnabled();
  await user.click(reinvite);
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(1);
});

test('more members load on request', async () => {
  const second = { ...coach, id: '00000000-0000-0000-0000-000000000009', displayName: 'Second Page' };
  fakeApi([
    { path: '/me', body: administrator },
    { path: /^\/members\?limit=50$/, body: page([coach], 'next') },
    { path: /cursor=next/, body: page([second]) },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  expect(await screen.findByText('Second Page')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
});
