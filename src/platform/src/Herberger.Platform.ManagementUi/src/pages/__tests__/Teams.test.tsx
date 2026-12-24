import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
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
  coachIds: [] as string[],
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
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, coachIds: [coach.id], version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  expect(await screen.findByRole('cell', { name: 'No coaches yet' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true });
  await user.click(await within(dialog).findByLabelText('Cole Coach'));
  await user.click(within(dialog).getByRole('button', { name: 'Save coaches', hidden: true }));

  expect(await screen.findByRole('cell', { name: 'Cole Coach' })).toBeInTheDocument();
  const put = calls.find((c) => c.method === 'PUT');
  expect(put?.body).toEqual({ memberIds: [coach.id] });
  expect(put?.headers['If-Match']).toBe('"2"');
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

test('coach selection cannot be saved until a failed load is retried successfully', async () => {
  let finishLoad!: () => void;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([{ ...team, coachIds: [coach.id] }]) },
    {
      path: '/members',
      status: 503,
      delay: new Promise<void>((resolve) => {
        finishLoad = resolve;
      }),
    },
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, coachIds: [coach.id], version: 3 } },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  const save = dialog.getByRole('button', { name: 'Save coaches', hidden: true });
  expect(dialog.getByText('Loading coach candidates…')).toBeInTheDocument();
  expect(save).toBeDisabled();

  finishLoad();
  expect(await dialog.findByText(/Coach candidates could not be loaded/)).toBeInTheDocument();
  await user.click(save);
  expect(calls.some((call) => call.method === 'PUT')).toBe(false);

  routes.push({ path: '/members', body: page([coach]) });
  await user.click(dialog.getByRole('button', { name: 'Retry loading coaches', hidden: true }));
  expect(await dialog.findByLabelText('Cole Coach')).toBeChecked();
  await user.click(save);
  expect(calls.find((call) => call.method === 'PUT')?.body).toEqual({ memberIds: [coach.id] });
});
