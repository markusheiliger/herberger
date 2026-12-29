import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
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

test('closing a coach picker during a page load keeps the result out of the next picker', async () => {
  const held = deferred();
  const other = { ...team, id: 'other', name: 'U19' };
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team, other]) },
    { path: /eligibleForCoaching=true&limit=50$/, body: page([], 'more') },
    { path: /eligibleForCoaching=true&limit=50&cursor=more$/, body: page([coach]), delay: held.promise },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  await user.click(await dialog.findByRole('button', { name: 'Load more eligible members', hidden: true }));
  expect(dialog.getByRole('button', { name: 'Loading eligible members…', hidden: true })).toHaveAttribute(
    'aria-busy',
    'true',
  );
  await user.click(dialog.getByRole('button', { name: 'Cancel', hidden: true }));
  await user.click(screen.getByRole('button', { name: 'Edit coaches of U19' }));
  const replacement = within(screen.getByRole('dialog', { name: 'Coaches of U19', hidden: true }));
  await replacement.findByRole('button', { name: 'Load more eligible members', hidden: true });
  held.resolve();
  expect(await screen.findByText('Load more eligible coaches for U17: 1 entries loaded.')).toBeInTheDocument();
  expect(replacement.queryByLabelText('Cole Coach')).not.toBeInTheDocument();
});

test('retrying the coach picker by keyboard focuses the result inside the dialog', async () => {
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: /eligibleForCoaching=true/, status: 503, body: { title: 'Unavailable' } },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  const retry = await dialog.findByRole('button', { name: 'Try again', hidden: true });
  routes.push({ path: /eligibleForCoaching=true/, body: page([coach]) });
  for (let i = 0; i < 20 && document.activeElement !== retry; i++) {
    await user.tab();
  }
  expect(retry).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await dialog.findByText('1 eligible members loaded.')).toHaveFocus();
});

test.each(['load more', 'retry', 'move away'])('final coach page respects keyboard focus: %s', async (scenario) => {
  const held = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: /eligibleForCoaching=true/, body: page([coach], 'next') },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  let button = await dialog.findByRole('button', { name: 'Load more eligible members', hidden: true });
  for (let i = 0; i < 20 && document.activeElement !== button; i++) {
    await user.tab();
  }
  if (scenario === 'retry') {
    routes.push({ path: /cursor=next/, status: 503, body: { title: 'Next page unavailable' } });
    await user.keyboard('{Enter}');
    button = await dialog.findByRole('button', { name: 'Try loading more eligible members again', hidden: true });
  }
  routes.push({
    path: /cursor=next/,
    body: page([{ ...coach, id: 'later', displayName: 'Another Coach' }]),
    delay: held.promise,
  });
  expect(button).toHaveFocus();
  await user.keyboard('{Enter}');
  if (scenario === 'move away') {
    await user.tab({ shift: true });
    expect(dialog.getByLabelText('Cole Coach')).toHaveFocus();
  }
  held.resolve();
  const result = await dialog.findByText('2 eligible members loaded.');
  if (scenario === 'move away') {
    expect(dialog.getByLabelText('Cole Coach')).toHaveFocus();
  } else {
    expect(result).toHaveFocus();
  }
});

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
  let current = team;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', reply: () => page([current]) },
    { path: /^\/members\?eligibleForCoaching=true&limit=50$/, body: page([], 'more') },
    { path: /eligibleForCoaching=true&limit=50&cursor=more$/, body: page([coach]) },
    {
      method: 'PUT',
      path: `/teams/${team.id}/coaches`,
      reply: () => {
        current = { ...team, coachIds: [coach.id], version: 3 };
        return current;
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  expect(await screen.findByRole('cell', { name: 'No coaches yet' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true });
  expect(within(dialog).getByText(/500 coaches and 32 KiB/)).toBeInTheDocument();
  await user.click(await within(dialog).findByRole('button', { name: 'Load more eligible members', hidden: true }));
  await user.click(await within(dialog).findByLabelText('Cole Coach'));
  await user.click(within(dialog).getByRole('button', { name: 'Save coaches', hidden: true }));

  expect(await screen.findByRole('cell', { name: '1 coach' })).toBeInTheDocument();
  const put = calls.find((c) => c.method === 'PUT');
  expect(put?.body).toEqual({ memberIds: [coach.id] });
  expect(put?.headers['If-Match']).toBe('"2"');
});

test('archiving needs confirmation', async () => {
  let current = team;
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', reply: () => page([current]) },
    { path: '/members', body: page([]) },
    {
      method: 'POST',
      path: `/teams/${team.id}/archive`,
      reply: () => {
        current = { ...team, archived: true, version: 3 };
        return current;
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Archive team U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Archive team', hidden: true });
  await user.click(within(dialog).getByRole('button', { name: 'Archive team', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('U17 is archived.');
  expect(screen.getByRole('cell', { name: 'Archived' })).toBeInTheDocument();
});
