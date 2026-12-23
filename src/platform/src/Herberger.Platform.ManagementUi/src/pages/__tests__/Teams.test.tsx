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

const staleVersion = {
  title: 'Conflict',
  detail: 'Someone else changed this record. Reload it and try again.',
  staleVersion: true,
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

test('a failed rename is announced in the dialog and can be retried with the edited name', async () => {
  const path = `/teams/${team.id}`;
  const routes = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    {
      method: 'PATCH',
      path,
      status: 503,
      body: { title: 'Unavailable', detail: 'The name could not be saved. Try again.' },
    },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Rename U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Rename U17', hidden: true }));
  const name = dialog.getByLabelText('New team name');
  await user.clear(name);
  await user.type(name, 'U18');
  await user.tab();
  await user.tab();
  const save = dialog.getByRole('button', { name: 'Save name', hidden: true });
  expect(save).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(dialog.getByRole('alert')).toHaveTextContent('The name could not be saved. Try again.');
  expect(name).toHaveValue('U18');
  expect(name).toHaveAttribute('aria-invalid', 'false');

  const retry = fakeApi([...routes, { method: 'PATCH', path, body: { ...team, name: 'U18', version: 3 } }]);
  expect(save).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('The team is now called U18.');
  expect(retry.find((call) => call.method === 'PATCH')?.body).toEqual({ name: 'U18' });
});

test('a failed roster save is announced in the dialog and can be retried with the edited selection', async () => {
  const path = `/teams/${team.id}/coaches`;
  const routes = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach]) },
    { path, body: page([]) },
    {
      method: 'PUT',
      path,
      status: 503,
      body: { title: 'Unavailable', detail: 'The coaches could not be saved. Try again.' },
    },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  const choice = await dialog.findByLabelText('Cole Coach');
  await user.click(choice);
  await user.tab();
  await user.tab();
  const save = dialog.getByRole('button', { name: 'Save coaches', hidden: true });
  expect(save).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(dialog.getByText('The coaches could not be saved. Try again.')).toHaveAttribute('role', 'alert');
  expect(choice).toBeChecked();

  const retry = fakeApi([...routes, { method: 'PUT', path, body: { ...team, version: 3 } }]);
  expect(save).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('The coaches of U17 are saved.');
  expect(retry.find((call) => call.method === 'PUT')?.body).toEqual({ memberIds: [coach.id] });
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

test('a stale rename lets the administrator refresh by keyboard and review the current name before saving', async () => {
  const path = `/teams/${team.id}`;
  const routes = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path, body: { ...team, name: 'Under 17', version: 3 } },
    { method: 'PATCH', path, status: 409, body: staleVersion },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Rename U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Rename U17', hidden: true }));
  const name = dialog.getByLabelText('New team name');
  await user.clear(name);
  await user.type(name, 'U18');
  await user.tab();
  await user.tab();
  await user.keyboard('{Enter}');
  const refresh = dialog.getByRole('button', { name: 'Refresh team', hidden: true });
  expect(refresh).toHaveFocus();
  expect(dialog.getByRole('button', { name: 'Save name', hidden: true })).toBeDisabled();
  expect(calls.find((call) => call.method === 'PATCH')?.headers['If-Match']).toBe('"2"');

  await user.keyboard('{Enter}');
  expect(await dialog.findByText(/Current team name: Under 17/)).toHaveFocus();
  expect(name).toHaveValue('U18');
  expect(calls.filter((call) => call.method === 'PATCH')).toHaveLength(1);
  const retry = fakeApi([...routes, { method: 'PATCH', path, body: { ...team, name: 'U18', version: 4 } }]);
  await user.tab();
  await user.tab();
  await user.tab();
  expect(dialog.getByRole('button', { name: 'Save name', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('The team is now called U18.');
  expect(retry.find((call) => call.method === 'PATCH')).toMatchObject({
    body: { name: 'U18' },
    headers: { 'If-Match': '"3"' },
  });
});

test('a stale roster save preserves local edits and retains concurrent assignments after keyboard refresh', async () => {
  const teamPath = `/teams/${team.id}`;
  const path = `${teamPath}/coaches`;
  const concurrent = { ...coach, id: 'concurrent', displayName: 'Newly assigned coach' };
  const removed = { ...coach, id: 'removed', displayName: 'Previously assigned coach' };
  const routes = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach, concurrent, removed]) },
    { path, body: page([removed]) },
    { method: 'PUT', path, status: 409, body: staleVersion },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  const choice = await dialog.findByLabelText('Cole Coach');
  await user.click(choice);
  await user.click(dialog.getByRole('button', { name: 'Save coaches', hidden: true }));
  expect(dialog.getByRole('button', { name: 'Refresh team and coaches', hidden: true })).toHaveFocus();

  const retry = fakeApi([
    ...routes,
    { path: teamPath, body: { ...team, version: 3 } },
    { path, body: page([concurrent]) },
    { method: 'PUT', path, body: { ...team, version: 4 } },
  ]);
  await user.keyboard('{Enter}');
  const review = await dialog.findByText(/Review the current assignments/);
  expect(review).toHaveFocus();
  expect(await dialog.findByRole('cell', { name: concurrent.displayName, hidden: true })).toBeInTheDocument();
  expect(choice).toBeChecked();
  expect(dialog.getByLabelText(concurrent.displayName)).toBeChecked();
  expect(dialog.getByLabelText(removed.displayName)).not.toBeChecked();
  expect(retry.some((call) => call.method === 'PUT')).toBe(false);
  for (let i = 0; i < 5; i++) {
    await user.tab();
  }
  expect(dialog.getByRole('button', { name: 'Save coaches', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('The coaches of U17 are saved.');
  expect(retry.find((call) => call.method === 'PUT')).toMatchObject({
    body: { memberIds: [concurrent.id, coach.id] },
    headers: { 'If-Match': '"3"' },
  });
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

test('a stale archive needs keyboard refresh and a new confirmation for the current team', async () => {
  const path = `/teams/${team.id}/archive`;
  const current = { ...team, name: 'U18', version: 3 };
  const routes = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: current },
  ];
  const calls = fakeApi([...routes, { method: 'POST', path, status: 409, body: staleVersion }]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Archive team U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Archive team', hidden: true }));
  await user.click(dialog.getByRole('button', { name: 'Archive team', hidden: true }));
  expect(await dialog.findByRole('button', { name: 'Refresh team', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await dialog.findByText(/Current team name: U18/)).toHaveFocus();
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(1);

  const retry = fakeApi([...routes, { method: 'POST', path, body: { ...current, archived: true, version: 4 } }]);
  await user.tab();
  await user.tab();
  expect(dialog.getByRole('button', { name: 'Archive team', hidden: true })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('status')).toHaveTextContent('U18 is archived.');
  expect(retry.find((call) => call.method === 'POST')?.headers['If-Match']).toBe('"3"');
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
