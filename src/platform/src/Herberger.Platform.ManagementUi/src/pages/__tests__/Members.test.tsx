import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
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

test('an invitation sends the antiforgery token and reconciles with later member pages', async () => {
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
    { path: '/members', body: page([coach], 'next') },
    { method: 'POST', path: '/members/invitations', status: 201, body: invited },
    { path: /\/members\?.*cursor=next$/, body: page([{ ...invited, status: 'active', version: 2 }], 'last') },
    { path: /\/members\?.*cursor=last$/, body: page([{ ...coach, id: 'last', displayName: 'Last member' }]) },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await screen.findByText('Cole Coach');
  await user.type(screen.getByLabelText('Email address'), 'new@example.org');
  await user.type(screen.getByLabelText('Name'), 'New Member');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Invitation email queued for new@example.org.');
  expect(screen.getByRole('cell', { name: 'New Member' })).toBeInTheDocument();
  const post = calls.find((c) => c.method === 'POST');
  expect(post?.headers['X-XSRF-TOKEN']).toBe('token-1');
  expect(post?.body).toEqual({ email: 'new@example.org', displayName: 'New Member', isAdministrator: false });

  const more = screen.getByRole('button', { name: 'Load more' });
  await user.click(more);
  expect(await screen.findByText('0 more items loaded. 2 shown.')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Revoke access for New Member' })).toBeInTheDocument();
  expect(within(screen.getByRole('row', { name: /^New Member / })).getByRole('cell', { name: 'Active' })).toBeVisible();
  expect(more).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('row', { name: /^Last member / })).toHaveFocus();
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

test('inviting a revoked member again confirms the email was queued', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([{ ...coach, status: 'revoked' }]) },
    { method: 'POST', path: `/members/${coach.id}/reinvite`, body: { ...coach, status: 'invited', version: 4 } },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Invite again Cole Coach' }));
  expect(await screen.findByRole('status')).toHaveTextContent('A new invitation email for Cole Coach is queued.');
});

test('another row can finish without clearing a pending grant or unlocking its stale row', async () => {
  const grantResponse = deferred();
  const inviteResponse = deferred();
  const revoked = { ...coach, id: 'revoked-member', displayName: 'Rory Member', status: 'revoked' };
  const granted = { ...coach, isAdministrator: true, version: 4 };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach, revoked]) },
    { method: 'PATCH', path: `/members/${coach.id}`, body: granted, delay: grantResponse.promise },
    {
      method: 'POST',
      path: `/members/${revoked.id}/reinvite`,
      body: { ...revoked, status: 'invited', version: 4 },
      delay: inviteResponse.promise,
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/members');
  const grant = await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' });
  const revoke = screen.getByRole('button', { name: 'Revoke access for Cole Coach' });
  const invite = screen.getByRole('button', { name: 'Invite again Rory Member' });
  await user.click(grant);
  await user.click(invite);
  expect(grant).toHaveTextContent('Saving…');
  expect(invite).toHaveTextContent('Queueing…');

  inviteResponse.resolve();
  expect(await screen.findByText('A new invitation email for Rory Member is queued.')).toBeVisible();
  expect(grant).toHaveAttribute('aria-busy', 'true');
  expect(revoke).toBeDisabled();
  await user.click(grant);
  await user.click(revoke);
  expect(screen.queryByRole('dialog', { name: 'Revoke access' })).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method !== 'GET')).toHaveLength(2);

  grantResponse.resolve();
  expect(await screen.findByText('Cole Coach now has administrator access.')).toBeVisible();
  const remove = screen.getByRole('button', { name: 'Remove administrator access for Cole Coach' });
  routes.push({ method: 'PATCH', path: `/members/${coach.id}`, body: { ...coach, version: 5 } });
  await user.click(remove);
  expect(await screen.findByText('Cole Coach no longer has administrator access.')).toBeVisible();
  expect(calls.filter(({ method }) => method === 'PATCH').map(({ headers }) => headers['If-Match'])).toEqual([
    '"3"',
    '"4"',
  ]);
});
