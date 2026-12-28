import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page } from '../../test/fakeApi';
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

test('overlapping row actions retain independent pending and final feedback', async () => {
  const other = { ...coach, id: 'other', displayName: 'Other Coach', email: 'other@example.org' };
  const held = deferred();
  const later = deferred();
  const first = { ...coach, isAdministrator: true, version: 4 };
  let current = coach;
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', reply: () => page([current, other]) },
    { method: 'PATCH', path: `/members/${coach.id}`, delay: held.promise, reply: () => (current = first) },
    {
      method: 'PATCH',
      path: `/members/${other.id}`,
      delay: later.promise,
      status: 412,
      body: { title: 'Changed', status: 412, detail: 'Reload the member and try again.' },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' }));
  await user.click(screen.getByRole('button', { name: 'Grant administrator access for Other Coach' }));
  const pending = (name: string) =>
    screen.getByRole('button', { name: `Saving… Grant administrator access for ${name}` });
  expect(pending(coach.displayName)).toHaveAttribute('aria-busy', 'true');
  expect(pending(other.displayName)).toHaveAttribute('aria-busy', 'true');
  held.resolve();
  expect(await screen.findByText('Cole Coach now has administrator access.')).toBeVisible();
  expect(pending(other.displayName)).toHaveAttribute('aria-busy', 'true');
  later.resolve();
  expect(await screen.findByText('Change access for Other Coach: Reload the member and try again.')).toBeVisible();
});

test('an empty list says how to add members', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  renderApp('/members');
  expect(await screen.findByText(/There are no members yet\. Invite someone/)).toBeInTheDocument();
});

test('a rejected invitation identifies the submitted draft without invalidating its replacement', async () => {
  const held = deferred();
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    {
      method: 'POST',
      path: '/members/invitations',
      status: 400,
      delay: held.promise,
      body: {
        title: 'Invalid',
        status: 400,
        detail: 'Correct the email address and retry.',
        errors: { email: ['Invalid address.'] },
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  const email = await screen.findByLabelText('Email address');
  await user.type(email, 'old');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));
  expect(screen.getByRole('button', { name: 'Sending…' })).toHaveAttribute('aria-busy', 'true');
  await user.clear(email);
  await user.type(email, 'new@example.org');
  held.resolve();
  expect(await screen.findByText('Invite old: Correct the email address and retry.')).toBeVisible();
  expect(email).toHaveValue('new@example.org');
  expect(email).not.toHaveAttribute('aria-invalid', 'true');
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
  let recorded = false;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', reply: () => page(recorded ? [coach, invited] : [coach]) },
    {
      method: 'POST',
      path: '/members/invitations',
      status: 201,
      reply: () => {
        recorded = true;
        return invited;
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await screen.findByText('Cole Coach');
  await user.type(screen.getByLabelText('Email address'), 'new@example.org');
  await user.type(screen.getByLabelText('Name'), 'New Member');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Invitation sent to new@example.org.');
  expect(screen.getByRole('cell', { name: 'New Member' })).toBeInTheDocument();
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
  let member = coach;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', reply: () => page([member]) },
    {
      method: 'POST',
      path: `/members/${coach.id}/revoke`,
      reply: () => {
        member = { ...coach, status: 'revoked', version: 4 };
        return member;
      },
    },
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

test('removing administrator access requires confirmation', async () => {
  let member = { ...coach, isAdministrator: true };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', reply: () => page([member]) },
    {
      method: 'PATCH',
      path: `/members/${coach.id}`,
      reply: () => {
        member = { ...member, isAdministrator: false, version: 4 };
        return member;
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Remove administrator access for Cole Coach' }));
  const dialog = await screen.findByRole('dialog', { name: 'Remove administrator access', hidden: true });
  expect(calls.filter(({ method }) => method === 'PATCH')).toHaveLength(0);
  await user.click(within(dialog).getByRole('button', { name: 'Remove administrator access', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('Cole Coach no longer has administrator access.');
  expect(calls.find(({ method }) => method === 'PATCH')?.body).toEqual({ isAdministrator: false });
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
