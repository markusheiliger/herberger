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
    { path: '/members', body: () => page(calls.some((call) => call.method === 'POST') ? [coach, invited] : [coach]) },
    { method: 'POST', path: '/members/invitations', status: 201, body: invited },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await screen.findByText('Cole Coach');
  await user.type(screen.getByLabelText('Email address'), 'new@example.org');
  await user.type(screen.getByLabelText('Name'), 'New Member');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Invitation sent to new@example.org.');
  expect(await screen.findByRole('cell', { name: 'New Member' })).toBeInTheDocument();
  const post = calls.find((c) => c.method === 'POST');
  expect(post?.headers['X-XSRF-TOKEN']).toBe('token-1');
  expect(post?.body).toEqual({
    email: 'new@example.org',
    displayName: 'New Member',
    isAdministrator: false,
    creationId: expect.stringMatching(/^[0-9a-f-]{36}$/),
  });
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
    {
      path: '/members',
      body: () =>
        page([calls.some((call) => call.method === 'POST') ? { ...coach, status: 'revoked', version: 4 } : coach]),
    },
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
  expect(await screen.findByRole('cell', { name: 'Access revoked' })).toBeInTheDocument();
  expect(calls.find((c) => c.method === 'POST')?.headers['If-Match']).toBe('"3"');
});

test('removing administrator access requires an action-named confirmation', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([{ ...coach, isAdministrator: true }]) },
    { method: 'PATCH', path: `/members/${coach.id}`, body: coach },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Remove administrator access for Cole Coach' }));
  expect(calls.some((call) => call.method === 'PATCH')).toBe(false);
  const dialog = await screen.findByRole('dialog', { name: 'Remove administrator access', hidden: true });
  expect(within(dialog).getByRole('button', { name: 'Cancel', hidden: true })).toHaveFocus();
  await user.click(within(dialog).getByRole('button', { name: 'Remove administrator access', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('Cole Coach no longer has administrator access.');
  expect(calls.find((call) => call.method === 'PATCH')?.body).toEqual({ isAdministrator: false });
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

test('a lost invitation is reconciled without clearing a replacement draft', async () => {
  let finish = () => {};
  const delay = new Promise<void>((resolve) => {
    finish = resolve;
  });
  const invited = { ...coach, email: 'original@example.org', displayName: 'Original', status: 'invited' };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    { method: 'POST', path: '/members/invitations', disconnect: true, delay },
    { path: /^\/members\/[0-9a-f-]{36}$/, body: invited },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  const email = await screen.findByLabelText('Email address');
  await user.type(email, invited.email);
  await user.type(screen.getByLabelText('Name'), invited.displayName);
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));
  await user.clear(email);
  await user.type(email, 'next@example.org');
  finish();

  expect(await screen.findByText('The previous submission was confirmed.')).toHaveFocus();
  expect(email).toHaveValue('next@example.org');
  const posts = calls.filter((call) => call.method === 'POST');
  expect(posts).toHaveLength(1);
  const { creationId } = posts[0]?.body as { creationId: string };
  expect(calls.filter((call) => call.path.startsWith('/members/') && call.method === 'GET')).toEqual([
    expect.objectContaining({ path: `/members/${creationId}` }),
  ]);
});
