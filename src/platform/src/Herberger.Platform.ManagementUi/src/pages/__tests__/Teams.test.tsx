import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

const coach = {
  id: '00000000-0000-0000-0000-000000000002',
  email: 'cole@example.org',
  displayName: 'Cole Coach',
  isAdministrator: false,
  status: 'active',
  invitedAt: '2026-01-01T10:00:00Z',
  version: 1,
};

const team = {
  id: '00000000-0000-0000-0000-0000000000a1',
  name: 'U17',
  archived: false,
  createdAt: '2026-01-01T10:00:00Z',
  version: 2,
};

test('creating a team with a taken name shows the conflict at the field', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach]) },
    {
      method: 'POST',
      path: '/teams',
      status: 409,
      body: { title: 'Conflict', status: 409, detail: 'A team is already called U17. Choose another name.' },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.type(await screen.findByLabelText('Team name'), 'U17');
  await user.click(screen.getByRole('button', { name: 'Create team' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Choose another name');
  expect(screen.getByLabelText('Team name')).toHaveAttribute('aria-invalid', 'true');
});

test('assigning a coach sends the selection with If-Match', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach]) },
    { path: `/teams/${team.id}/coaches`, body: page([]) },
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true });
  await user.click(await within(dialog).findByLabelText('Cole Coach'));
  await user.click(within(dialog).getByRole('button', { name: 'Save coaches', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent('The coaches of U17 are saved.');
  const put = calls.find((c) => c.method === 'PUT');
  expect(put?.body).toEqual({ memberIds: [coach.id] });
  expect(put?.headers['If-Match']).toBe('"2"');
});

test('saving another coach change omits revoked members and retains eligible assignments', async () => {
  const revoked = { ...coach, id: 'revoked', displayName: 'Revoked Coach', status: 'revoked' };
  const unassignedRevoked = { ...revoked, id: 'unassigned', displayName: 'Unassigned Revoked Member' };
  const retained = { id: 'retained', displayName: 'Retained Coach', status: 'active' };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach, revoked, unassignedRevoked]) },
    { path: `/teams/${team.id}/coaches`, body: page([retained, revoked]) },
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  expect(await dialog.findByText('Revoked Coach (revoked)')).toBeInTheDocument();
  expect(dialog.queryByLabelText(/Revoked Coach|Unassigned Revoked Member/)).not.toBeInTheDocument();
  await user.click(await dialog.findByLabelText('Cole Coach'));
  await user.click(dialog.getByRole('button', { name: 'Save coaches', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent('The coaches of U17 are saved.');
  expect(calls.find((call) => call.method === 'PUT')?.body).toEqual({ memberIds: [retained.id, coach.id] });
});

test('archiving needs confirmation', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([]) },
    { method: 'POST', path: `/teams/${team.id}/archive`, body: { ...team, archived: true, version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Archive team U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Archive team', hidden: true });
  await user.click(within(dialog).getByRole('button', { name: 'Archive team', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('U17 is archived.');
  expect(screen.getByRole('cell', { name: 'Archived' })).toBeInTheDocument();
});

test('a failed member load is reported and can be retried', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}/coaches`, body: page([coach]) },
    { path: '/members', status: 500, body: { title: 'Error', status: 500, detail: 'The members are unavailable.' } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true });
  expect(await screen.findByText(/The members are unavailable\./)).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'Cole Coach', hidden: true })).toBeInTheDocument();

  fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach]) },
  ]);
  await user.click(within(dialog).getByRole('button', { name: 'Try loading members again', hidden: true }));
  expect(await within(dialog).findByLabelText('Cole Coach')).toBeChecked();
  expect(calls.filter((c) => c.path.startsWith('/members'))).toHaveLength(1);
});

test('members beyond the first page can be loaded and chosen as coaches', async () => {
  const later = { ...coach, id: '00000000-0000-0000-0000-000000000003', displayName: 'Lena Later' };
  const firstRosterPage = Array.from({ length: 100 }, (_, i) => ({
    id: `assigned-${i}`,
    displayName: `Assigned coach ${i}`,
    status: 'active',
  }));
  const retained = { id: 'retained', displayName: 'Coach beyond the first roster page', status: 'active' };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach], 'next') },
    { path: /\/members\?.*cursor=next/, body: page([later]) },
    { path: `/teams/${team.id}/coaches`, body: page(firstRosterPage, 'roster-next') },
    { path: /\/coaches\?.*cursor=roster-next/, body: page([retained]) },
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true });
  expect(await within(dialog).findByLabelText('Cole Coach')).toBeInTheDocument();
  expect(within(dialog).queryByLabelText('Lena Later')).not.toBeInTheDocument();
  const save = within(dialog).getByRole('button', { name: 'Save coaches', hidden: true });
  expect(save).toBeDisabled();

  await user.click(within(dialog).getByRole('button', { name: 'Load more members', hidden: true }));
  await user.click(within(dialog).getByRole('button', { name: 'Load more', hidden: true }));
  expect(await within(dialog).findByText(retained.displayName)).toBeInTheDocument();
  await user.click(await within(dialog).findByLabelText('Lena Later'));
  await user.click(save);

  expect(await screen.findByRole('status')).toHaveTextContent('The coaches of U17 are saved.');
  expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({
    memberIds: [...firstRosterPage.map((item) => item.id), retained.id, later.id],
  });
});
