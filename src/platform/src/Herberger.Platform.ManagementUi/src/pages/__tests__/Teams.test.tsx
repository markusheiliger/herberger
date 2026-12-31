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
    {
      path: '/teams',
      body: () => page([calls.some((call) => call.method === 'PUT') ? { ...team, coachIds: [coach.id] } : team]),
    },
    {
      path: /\/members\?eligibleForCoaching=true&limit=50$/,
      body: page([{ ...administrator, status: 'active' }], 'coach-page'),
    },
    { path: /\/members\?eligibleForCoaching=true&limit=50&cursor=coach-page$/, body: page([coach]) },
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, coachIds: [coach.id], version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  expect(await screen.findByRole('cell', { name: 'No coaches yet' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true });
  expect(within(dialog).getByText(/at most 500 coaches \(32 KiB/)).toBeInTheDocument();
  await user.click(await within(dialog).findByRole('button', { name: 'Load more', hidden: true }));
  await user.click(await within(dialog).findByLabelText('Cole Coach'));
  await user.click(within(dialog).getByRole('button', { name: 'Save coaches', hidden: true }));

  expect(await screen.findByRole('cell', { name: '1 assigned' })).toBeInTheDocument();
  const put = calls.find((c) => c.method === 'PUT');
  expect(put?.body).toEqual({ memberIds: [coach.id] });
  expect(put?.headers['If-Match']).toBe('"2"');
});

test('archiving needs confirmation', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: () => page([{ ...team, archived: calls.some((call) => call.method === 'POST') }]) },
    { path: '/members', body: page([]) },
    { method: 'POST', path: `/teams/${team.id}/archive`, body: { ...team, archived: true, version: 3 } },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Archive team U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Archive team', hidden: true });
  await user.click(within(dialog).getByRole('button', { name: 'Archive team', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('U17 is archived.');
  expect(await screen.findByRole('cell', { name: 'Archived' })).toBeInTheDocument();
});
