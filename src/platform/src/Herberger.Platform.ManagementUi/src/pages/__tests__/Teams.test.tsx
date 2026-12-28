import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import {
  administrator,
  deferred,
  fakeApi,
  page,
  unsupportedMediaMessage,
  unsupportedMediaProblem,
  type FakeRoute,
} from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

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
  coachAssignmentVersion: 2,
};

const archivedTeam = { ...team, archived: true, version: 3 };
const teamPath = `/teams/${team.id}`;
const missingTeam = { path: teamPath, status: 404, body: { title: 'Not found' } };
const teamConflict = {
  type: 'https://herberger.app/problems/conflict',
  title: 'This change conflicts with the current state.',
  status: 409,
};
const archivedConflict = {
  ...teamConflict,
  detail: "This team is archived and can't be changed. Create a new team if you need one.",
};

async function closeUnavailableTeam(dialog: HTMLElement, user: ReturnType<typeof userEvent.setup>, archived: boolean) {
  const form = within(dialog);
  const message = archived
    ? 'This team is archived. Close this dialog to return to the list.'
    : 'This team could not be found. Close this dialog to return to the list.';
  expect((await form.findByText(message)).closest('[aria-live="assertive"]')).not.toBeNull();
  expect(form.getAllByText(message)).toHaveLength(1);
  expect(
    form.queryByText(/could not be confirmed|check the current team|review (the current team|them)|team changed/i),
  ).not.toBeInTheDocument();
  const close = form.getByRole('button', { name: 'Close' });
  expect(form.getAllByRole('button')).toEqual([close]);
  expect(close).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(dialog).not.toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'All teams' })).toHaveFocus();
  for (const name of ['Rename U17', 'Edit coaches of U17', 'Archive team U17']) {
    expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
  }
  if (archived) {
    expect(
      within(screen.getByRole('row', { name: /U17/ })).getByRole('cell', { name: 'Archived' }),
    ).toBeInTheDocument();
  } else {
    expect(screen.queryByRole('cell', { name: 'U17' })).not.toBeInTheDocument();
  }
}

const verificationProblem = {
  title: 'Forbidden',
  detail: 'The request could not be verified. Reload the page and try again.',
};

test.each(
  [
    { opener: null, submit: 'Create team', method: 'POST', suffix: null },
    { opener: 'Rename U17', submit: 'Save name', method: 'PATCH', suffix: '' },
    { opener: 'Edit coaches of U17', submit: 'Save coaches', method: 'PUT', suffix: '/coaches' },
    { opener: 'Archive team U17', submit: 'Archive team', method: 'POST', suffix: '/archive' },
  ].flatMap((operation) => ['success', 'unconfirmed', 'checking'].map((result) => ({ ...operation, result }))),
)('a late $submit result ($result) cannot override a confirmed pagination denial', async (operation) => {
  const next = deferred();
  const late = deferred();
  const deniedStatus = operation.result === 'success' ? 401 : 403;
  const path = `/teams/${team.id}`;
  const mutationPath = operation.suffix === null ? '/teams' : `${path}${operation.suffix}`;
  const draftName = 'Draft team';
  const updated = {
    ...team,
    name: operation.suffix === '' || operation.suffix === null ? draftName : team.name,
    archived: operation.suffix === '/archive',
    version: team.version + 1,
  };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team], 'later') },
    { path: /\/teams\?.*cursor=later$/, status: deniedStatus, delay: next.promise },
    { path, body: team },
    { path: `${path}/coaches`, body: page([]) },
    { path: '/members', body: page([coach]) },
    {
      method: operation.method,
      path: mutationPath,
      ...(operation.result === 'success' ? { body: updated } : { failure: 'transport' }),
      ...(operation.result === 'checking' ? {} : { delay: late.promise }),
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  await act(async () => renderApp('/teams'));
  expect(screen.getByRole('cell', { name: team.name })).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(calls.at(-1)?.path).toMatch(/cursor=later$/);

  let submit: HTMLElement;
  if (operation.opener === null) {
    await user.type(screen.getByLabelText('Team name'), draftName);
    submit = screen.getByRole('button', { name: operation.submit });
  } else {
    await user.click(screen.getByRole('button', { name: operation.opener }));
    const dialog = within(screen.getByRole('dialog', { hidden: true }));
    if (operation.method === 'PATCH') {
      const field = dialog.getByLabelText('New team name');
      await user.clear(field);
      await user.type(field, draftName);
    }
    if (operation.method === 'PUT') await user.click(await dialog.findByLabelText(coach.displayName));
    submit = dialog.getByRole('button', { name: operation.submit, hidden: true });
  }

  routes.push({ path: /^\/teams\/[^/]+$/, body: updated, delay: late.promise });
  const before = calls.length;
  await user.click(submit);
  if (operation.result === 'checking') {
    await vi.waitFor(() => expect(calls.slice(before).some(({ method }) => method === 'GET')).toBe(true));
  }

  await act(async () => next.resolve());
  const main = within(screen.getByRole('main'));
  expect(main.getByRole('alert')).toHaveTextContent(
    deniedStatus === 401 ? 'Sign in again' : 'Ask one of the club’s administrators',
  );
  const focus = operation.opener === null ? submit : main.getByRole('heading', { name: 'All teams' });
  expect(focus).toHaveFocus();

  await act(async () => late.resolve());
  expect(focus).toHaveFocus();
  expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument();
  expect(screen.queryByText(/U17|Draft team|could not be confirmed/i)).not.toBeInTheDocument();
  if (operation.opener === null) {
    expect(submit).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByLabelText('Team name')).toHaveValue(draftName);
  }
  expect(calls.slice(before).map(({ method }) => method)).toEqual(
    operation.result === 'checking' ? [operation.method, 'GET'] : [operation.method],
  );
});

test('a verification rejection on retry preserves the original team submission for checking', async () => {
  const id = '00000000-0000-4000-8000-0000000000a2';
  const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
  const lookup = `/teams/${id}`;
  const rejection = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([]) },
    { path: '/teams', method: 'POST', failure: 'transport' },
    { path: lookup, status: 404 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  const name = await screen.findByLabelText('Team name');
  await user.type(name, 'U18');
  await user.click(screen.getByRole('button', { name: 'Create team' }));
  const retry = await screen.findByRole('button', { name: 'Retry team creation' });
  routes.push({ path: '/teams', method: 'POST', status: 403, body: verificationProblem, delay: rejection.promise });
  await user.click(retry);
  await act(async () => rejection.resolve());
  expect(await screen.findByText(verificationProblem.detail)).toBeVisible();
  expect(name).toHaveValue('U18');
  expect(calls.filter((call) => call.path === lookup)).toHaveLength(1);
  expect(calls.filter((call) => call.method === 'POST').map((call) => call.body)).toEqual([
    { creationId: id, name: 'U18' },
    { creationId: id, name: 'U18' },
  ]);
  routes.push({ path: lookup, body: { ...team, id, name: 'U18' } });
  await user.click(screen.getByRole('button', { name: 'Check team' }));
  expect(await screen.findByRole('cell', { name: 'U18' })).toBeVisible();
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(2);
  random.mockRestore();
});

test.each(['create', 'rename'])('a rejected team %s announces and associates the name correction', async (form) => {
  const renaming = form === 'rename';
  const correction = 'Enter a team name with at most 120 characters.';
  const method = renaming ? 'PATCH' : 'POST';
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    {
      method,
      path: renaming ? `/teams/${team.id}` : '/teams',
      status: 400,
      body: { title: 'Validation failed', errors: { name: [correction] } },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  if (renaming) await user.click(await screen.findByRole('button', { name: 'Rename U17' }));
  const surface = renaming ? within(await screen.findByRole('dialog')) : screen;
  const name = await surface.findByLabelText(renaming ? 'New team name' : 'Team name');
  const alert = surface.getByRole('alert');
  await user.clear(name);
  await user.type(name, 'Draft team{Enter}');

  await vi.waitFor(() => expect(alert).toHaveTextContent(correction));
  expect(name).toHaveAttribute('aria-invalid', 'true');
  expect(name).toHaveAccessibleDescription(correction);
  expect(name).toHaveValue('Draft team');

  await user.type(name, ' edited');
  expect(name).toHaveFocus();
  expect(name).toHaveAttribute('aria-invalid', 'false');
  expect(name).not.toHaveAttribute('aria-describedby');
  expect(alert).toBeEmptyDOMElement();
  expect(calls.filter((call) => call.method === method)).toHaveLength(1);
});

test.each([false, true])('a team name conflict only applies to the submitted name (edited: %s)', async (edited) => {
  const response = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: '/members', body: page([coach]) },
    {
      method: 'POST',
      path: '/teams',
      status: 409,
      delay: response.promise,
      body: { title: 'Conflict', status: 409, detail: 'A team is already called U17. Choose another name.' },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  const name = await screen.findByLabelText('Team name');
  await user.type(name, 'U17{Enter}');
  expect(screen.getByRole('button', { name: /Creating/ })).toHaveAttribute('aria-busy', 'true');
  if (edited) await user.type(name, ' B');
  await act(async () => response.resolve());
  const alert = screen.getByRole('alert');
  expect(alert).toHaveAttribute('aria-live', 'assertive');
  expect(screen.getByRole('button', { name: 'Create team' })).toHaveAttribute('aria-busy', 'false');
  if (edited) {
    expect(alert).toHaveTextContent(/^The earlier submission was rejected\. Review and submit the current draft\.$/);
  } else {
    expect(alert).toHaveTextContent('Choose another name');
    expect(name).toHaveAttribute('aria-invalid', 'true');
    expect(name).toHaveAccessibleDescription(/Choose another name/);
    await user.type(name, ' B');
    expect(alert).toBeEmptyDOMElement();
  }
  expect(name).toHaveFocus();
  expect(name).toHaveAttribute('aria-invalid', 'false');
  expect(name).not.toHaveAttribute('aria-describedby');
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test('a team stays actionable and focused when its authoritative page arrives', async () => {
  const later = deferred();
  const created = { ...team, id: 'new', name: 'New team', version: 1 };
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team], 'later') },
    { method: 'POST', path: '/teams', body: created },
    {
      path: /\/teams\?.*cursor=later$/,
      body: page([{ ...created, name: 'Updated team', version: 2 }], 'last'),
      delay: later.promise,
    },
    { path: /\/teams\?.*cursor=last$/, body: page([{ ...team, id: 'last', name: 'Last team' }]) },
  ]);
  const user = userEvent.setup();
  await act(async () => renderApp('/teams'));
  await user.type(screen.getByLabelText('Team name'), created.name);
  await user.click(screen.getByRole('button', { name: 'Create team' }));
  const rename = await screen.findByRole('button', { name: 'Rename New team' });
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  rename.focus();
  await act(async () => later.resolve());
  expect(screen.getByRole('button', { name: 'Rename Updated team' })).toBe(rename);
  expect(rename).toHaveFocus();
  expect(screen.queryByRole('button', { name: 'Rename New team' })).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(await screen.findByRole('row', { name: /^Last team / })).toHaveFocus();
});

test.each(['committed', 'unavailable', 'late'])(
  'an unconfirmed team creation checks the original ID (%s)',
  async (result) => {
    const id = '00000000-0000-4000-8000-0000000000a2';
    const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/teams', body: page([{ ...team, archived: true }]) },
      { method: 'POST', path: '/teams', status: 502 },
    ];
    const calls = fakeApi(routes);
    const created = { ...team, id, version: 1 };
    const lookup = { path: `/teams/${id}`, body: created };
    const user = userEvent.setup();
    await act(async () => renderApp('/teams'));
    expect(screen.getByRole('cell', { name: team.name })).toBeVisible();
    routes.push(
      result === 'unavailable'
        ? { path: lookup.path, status: 503 }
        : result === 'late'
          ? { path: lookup.path, status: 404 }
          : lookup,
    );
    const name = screen.getByLabelText('Team name');
    await user.type(name, team.name);
    await user.click(screen.getByRole('button', { name: 'Create team' }));
    if (result === 'unavailable') {
      expect(await screen.findByRole('alert')).toHaveTextContent('The check is unavailable');
      expect(name).toHaveValue(team.name);
      expect(screen.queryByRole('button', { name: `Rename ${team.name}` })).not.toBeInTheDocument();
      routes.push(lookup);
      await user.click(screen.getByRole('button', { name: 'Check team' }));
    } else if (result === 'late') {
      expect(await screen.findByRole('alert')).toHaveTextContent('The submission was not found yet');
      expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
      routes.push({ method: 'POST', path: '/teams', status: 409 }, lookup);
      const retry = screen.getByRole('button', { name: 'Retry team creation' });
      retry.focus();
      await user.keyboard('{Enter}');
      expect(screen.getByRole('button', { name: 'Create team' })).toHaveFocus();
    }
    expect(await screen.findByRole('button', { name: `Rename ${team.name}` })).toBeInTheDocument();
    expect(name).toHaveValue('');
    const submission = { creationId: id, name: team.name };
    expect(calls.filter(({ method }) => method === 'POST').map(({ body }) => body)).toEqual(
      result === 'late' ? [submission, submission] : [submission],
    );
    random.mockRestore();
  },
);

test('a retry conflict after a by-ID miss allows a corrected team submission', async () => {
  const id = '00000000-0000-4000-8000-0000000000a2';
  const correctedId = '00000000-0000-4000-8000-0000000000a3';
  const corrected = { ...team, id: correctedId, name: 'U18' };
  const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id).mockReturnValueOnce(correctedId);
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { method: 'POST', path: '/teams', status: 502 },
    { path: `/teams/${id}`, status: 404 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  const name = await screen.findByLabelText('Team name');
  await user.type(name, team.name);
  const submit = screen.getByRole('button', { name: 'Create team' });
  await user.click(submit);
  const retry = await screen.findByRole('button', { name: 'Retry team creation' });
  routes.push({
    method: 'POST',
    path: '/teams',
    status: 409,
    body: {
      type: 'https://herberger.app/problems/conflict',
      title: 'This change conflicts with the current state.',
      status: 409,
      detail: 'An active team already has this name. Choose a different name.',
    },
  });
  retry.focus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('alert')).toHaveTextContent('Choose a different name.');
  expect(name).toHaveValue(team.name);
  expect(name).toHaveAttribute('aria-invalid', 'true');
  expect(submit).toHaveFocus();
  expect(submit).toHaveAttribute('aria-disabled', 'false');
  expect(screen.queryByRole('button', { name: 'Check team' })).not.toBeInTheDocument();
  await user.clear(name);
  await user.type(name, corrected.name);
  const posts = () => calls.filter(({ method }) => method === 'POST').map(({ body }) => body);
  const original = { creationId: id, name: team.name };
  expect(posts()).toEqual([original, original]);
  routes.push({ method: 'POST', path: '/teams', status: 201, body: corrected });
  await user.click(submit);
  expect(await screen.findByRole('cell', { name: corrected.name })).toBeInTheDocument();
  expect(posts()).toEqual([original, original, { creationId: corrected.id, name: corrected.name }]);
  random.mockRestore();
});

test('a definitive validation rejection on team retry leaves the edited draft ready to submit', async () => {
  const id = '00000000-0000-4000-8000-0000000000a2';
  const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
  const response = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([]) },
    { method: 'POST', path: '/teams', status: 502 },
    { path: `/teams/${id}`, status: 404 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  const name = await screen.findByLabelText('Team name');
  await user.type(name, 'Original{Enter}');
  const retry = await screen.findByRole('button', { name: 'Retry team creation' });
  await user.clear(name);
  await user.type(name, 'New team');
  routes.push({
    method: 'POST',
    path: '/teams',
    status: 400,
    delay: response.promise,
    body: { title: 'Validation failed', errors: { name: ['Original is not an allowed team name.'] } },
  });
  await user.click(retry);
  expect(retry).toHaveAttribute('aria-busy', 'true');
  await user.click(name);
  await act(async () => response.resolve());

  const alert = screen.getByRole('alert');
  expect(alert).toHaveAttribute('aria-live', 'assertive');
  expect(alert).toHaveTextContent(/^The earlier submission was rejected\. Review and submit the current draft\.$/);
  expect(retry).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Check team' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Create team' })).toHaveAttribute('aria-disabled', 'false');
  expect(name).toHaveValue('New team');
  expect(name).toHaveAttribute('aria-invalid', 'false');
  expect(name).not.toHaveAttribute('aria-describedby');
  expect(name).toHaveFocus();
  const original = { creationId: id, name: 'Original' };
  expect(calls.filter(({ method }) => method === 'POST').map(({ body }) => body)).toEqual([original, original]);
  expect(calls.filter(({ path }) => path === `/teams/${id}`)).toHaveLength(1);
  random.mockRestore();
});

test('assigning a coach sends the selection with If-Match', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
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

test.each([
  ['stale version', 'Someone else changed this record. Reload it and try again.'],
  ['duplicate name', 'An active team already has this name. Choose a different name.'],
])('a rename rejected for %s keeps the draft for an active team', async (_, detail) => {
  const current = { ...team, name: 'U19', version: 3 };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: current },
    {
      method: 'PATCH',
      path: teamPath,
      status: 409,
      body: { ...teamConflict, detail },
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Rename U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Rename U17' }));
  const name = dialog.getByLabelText('New team name');
  const save = dialog.getByRole('button', { name: 'Save name', hidden: true });
  await user.clear(name);
  await user.type(name, 'U18');
  await user.click(save);
  expect((await dialog.findByText(detail)).closest('[role="alert"]')).not.toBeNull();
  expect(save).toHaveFocus();
  expect(name).toHaveValue('U18');

  await user.click(dialog.getByRole('button', { name: 'Check current team', hidden: true }));
  expect(await dialog.findByText(/Current team name: U19/)).toHaveAttribute('role', 'status');
  expect(name).toHaveValue('U18');
  routes.push({ method: 'PATCH', path: `/teams/${team.id}`, body: { ...team, name: 'U18', version: 4 } });
  await user.click(save);
  expect(await screen.findByRole('cell', { name: 'U18' })).toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'PATCH').map(({ headers }) => headers['If-Match'])).toEqual([
    '"2"',
    '"3"',
  ]);
});

test.each([
  { method: 'PATCH', opener: 'Rename U17', title: 'Rename U17', save: 'Save name', retry: false },
  { method: 'PUT', opener: 'Edit coaches of U17', title: 'Coaches of U17', save: 'Save coaches', retry: false },
  { method: 'PATCH', opener: 'Rename U17', title: 'Rename U17', save: 'Save name', retry: true },
])('an archived $method conflict offers only Close after confirmation (retry: $retry)', async (operation) => {
  const coaches = operation.method === 'PUT';
  const roster = `${teamPath}/coaches`;
  const path = coaches ? roster : teamPath;
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: team },
    { path: '/members', body: page([coach]) },
    { path: roster, body: page([]) },
    { method: operation.method, path, status: 409, body: archivedConflict },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  const opener = await screen.findByRole('button', { name: operation.opener });
  expect(within(screen.getByRole('row', { name: /U17/ })).getByRole('cell', { name: 'Active' })).toBeInTheDocument();
  opener.focus();
  await user.keyboard('{Enter}');
  const dialog = screen.getByRole('dialog', { name: operation.title });
  const form = within(dialog);
  if (coaches) {
    (await form.findByRole('checkbox', { name: coach.displayName })).focus();
    await user.keyboard(' ');
  } else {
    form.getByLabelText('New team name').focus();
    await user.keyboard(' renamed');
  }
  routes.push(
    operation.retry
      ? { path: teamPath, status: 503, delay: pending.promise }
      : { path: teamPath, body: archivedTeam, delay: pending.promise },
  );
  const beforeSave = calls.length;
  const save = form.getByRole('button', { name: operation.save });
  save.focus();
  await user.keyboard('{Enter}');
  expect(await form.findByRole('button', { name: 'Checking team…' })).toHaveFocus();
  pending.resolve();

  if (operation.retry) {
    const check = await form.findByRole('button', { name: 'Check current team' });
    expect(save).toHaveAttribute('aria-disabled', 'true');
    await user.keyboard('{Enter}');
    routes.push({ path: teamPath, body: archivedTeam });
    check.focus();
    await user.keyboard('{Enter}');
  }

  await closeUnavailableTeam(dialog, user, true);
  expect(calls.slice(beforeSave).map(({ method, path }) => [method, path])).toEqual([
    [operation.method, path],
    ['GET', teamPath],
    ...(operation.retry ? [['GET', teamPath]] : []),
  ]);
});

test.each([
  { scenario: 'archived during the roster read', archived: true, readRoster: true },
  { scenario: 'missing during the roster read', archived: false, readRoster: true },
  { scenario: 'missing on the first read', archived: false, readRoster: false },
])('opening the coach editor for a team $scenario offers only Close', async ({ archived, readRoster }) => {
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    readRoster ? { path: teamPath, body: team } : { ...missingTeam, delay: pending.promise },
    {
      path: `${teamPath}/coaches`,
      delay: pending.promise,
      ...(archived ? { body: page([]) } : { status: 404, body: { title: 'Not found' } }),
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = screen.getByRole('dialog', { name: 'Coaches of U17' });
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  expect(within(dialog).getByRole('button', { name: 'Save coaches' })).toBeDisabled();
  if (readRoster) {
    await vi.waitFor(() => expect(calls.some(({ path }) => path.startsWith(`${teamPath}/coaches?`))).toBe(true));
    routes.push(archived ? { path: teamPath, body: archivedTeam } : missingTeam);
  }
  pending.resolve();

  await closeUnavailableTeam(dialog, user, archived);
  expect(calls.every(({ method }) => method === 'GET')).toBe(true);
});

test('explicitly checking an archived team removes stale rename guidance and actions', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team], 'later') },
    { path: '/teams?limit=50&cursor=later', body: page([team, { ...team, id: 'another-team', name: 'U19' }]) },
    { method: 'PATCH', path: teamPath, status: 409, body: { title: 'Team changed. Check the current team.' } },
    { path: teamPath, body: archivedTeam },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Rename U17' }));
  const dialog = await screen.findByRole('dialog', { name: 'Rename U17' });
  const form = within(dialog);
  await user.click(form.getByRole('button', { name: 'Save name' }));
  await user.click(await form.findByRole('button', { name: 'Check current team' }));
  await closeUnavailableTeam(dialog, user, true);
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(await screen.findByRole('cell', { name: 'U19' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Archived' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Rename U17' })).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method !== 'GET').map(({ method }) => method)).toEqual(['PATCH']);
});

test.each([
  { method: 'PATCH', opener: 'Rename U17', title: 'Rename U17', save: 'Save name', archived: true },
  { method: 'PUT', opener: 'Edit coaches of U17', title: 'Coaches of U17', save: 'Save coaches', archived: false },
])('a team confirmed unavailable after an unconfirmed $method offers only Close', async (operation) => {
  const roster = `${teamPath}/coaches`;
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: team },
    { path: '/members', body: page([coach]) },
    { path: roster, body: page([]) },
    { method: operation.method, path: operation.method === 'PUT' ? roster : teamPath, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: operation.opener }));
  const dialog = screen.getByRole('dialog', { name: operation.title });
  const form = within(dialog);
  if (operation.method === 'PUT') await user.click(await form.findByLabelText(coach.displayName));
  routes.push(
    operation.archived
      ? { path: teamPath, body: archivedTeam, delay: pending.promise }
      : { ...missingTeam, delay: pending.promise },
  );
  await user.click(form.getByRole('button', { name: operation.save }));
  expect(await form.findByRole('button', { name: 'Checking team…' })).toHaveFocus();
  pending.resolve();

  await closeUnavailableTeam(dialog, user, operation.archived);
  expect(calls.filter(({ method }) => method !== 'GET').map(({ method }) => method)).toEqual([operation.method]);
});

test('a rejected coach save is announced in the dialog without losing the selection or focus', async () => {
  const path = `/teams/${team.id}/coaches`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: '/members', body: page([coach]) },
    { path, body: page([]) },
    {
      method: 'PUT',
      path,
      status: 415,
      body: unsupportedMediaProblem,
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17' }));
  const choice = await dialog.findByLabelText(coach.displayName);
  await user.click(choice);
  const save = dialog.getByRole('button', { name: 'Save coaches', hidden: true });
  await user.click(save);
  expect((await dialog.findByText(unsupportedMediaMessage)).closest('[role="alert"]')).not.toBeNull();
  expect(save).toHaveFocus();
  expect(choice).toBeChecked();

  routes.push({ method: 'PUT', path, body: { ...team, version: 3 } });
  await user.keyboard('{Enter}');
  expect(await screen.findByText('The coaches of U17 are saved.')).toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'PUT').map(({ body }) => body)).toEqual([
    { memberIds: [coach.id] },
    { memberIds: [coach.id] },
  ]);
});

test('a coach validation error is announced in the dialog and describes the checkbox group', async () => {
  const path = `/teams/${team.id}/coaches`;
  const correction = 'Choose only members who are eligible to coach.';
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: '/members', body: page([coach]) },
    { path, body: page([]) },
    {
      method: 'PUT',
      path,
      status: 400,
      body: { title: 'Validation failed', errors: { memberIds: [correction] } },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17' }));
  const choice = await dialog.findByRole('checkbox', { name: coach.displayName });
  const group = dialog.getByRole('group', { name: /Choose the members/ });
  const alert = dialog.getByRole('alert');
  choice.focus();
  await user.keyboard(' ');
  dialog.getByRole('button', { name: 'Save coaches' }).focus();
  await user.keyboard('{Enter}');

  await vi.waitFor(() => expect(alert).toHaveTextContent(correction));
  expect(group).toHaveAttribute('aria-invalid', 'true');
  expect(group).toHaveAccessibleDescription(correction);
  expect(choice).toBeChecked();

  choice.focus();
  await user.keyboard(' ');
  expect(choice).toHaveFocus();
  expect(choice).not.toBeChecked();
  expect(group).toHaveAttribute('aria-invalid', 'false');
  expect(group).not.toHaveAttribute('aria-describedby');
  expect(alert).toBeEmptyDOMElement();
  expect(calls.filter(({ method }) => method === 'PUT')).toHaveLength(1);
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
  expect(dialog).toHaveTextContent(
    'Any active analyses are withdrawn, and their jobs lose Platform access immediately. Nothing is deleted.',
  );
  await user.click(within(dialog).getByRole('button', { name: 'Archive team', hidden: true }));
  expect(await screen.findByRole('status')).toHaveTextContent('U17 is archived.');
  expect(screen.getByRole('cell', { name: 'Archived' })).toBeInTheDocument();
});

test.each([{ status: undefined }, { status: 409 }])(
  'archive reconciliation ($status) closes and restores focus when already archived',
  async ({ status }) => {
    const archivePath = `/teams/${team.id}/archive`;
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/teams', body: page([team]) },
      status === undefined
        ? { method: 'POST', path: archivePath, failure: 'transport' }
        : { method: 'POST', path: archivePath, status },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/teams');
    await user.click(await screen.findByRole('button', { name: 'Archive team U17' }));
    const dialog = within(screen.getByRole('dialog', { name: 'Archive team', hidden: true }));
    routes.push({ path: `/teams/${team.id}`, body: { ...team, archived: true, version: 3 } });
    await user.tab();
    expect(dialog.getByRole('button', { name: 'Archive team', hidden: true })).toHaveFocus();
    await user.keyboard('{Enter}');

    expect(await screen.findByText('U17 is archived.')).toBeVisible();
    expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'All teams' })).toHaveFocus();
    expect(screen.getByRole('cell', { name: 'Archived' })).toBeVisible();
    expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
    expect(calls.filter(({ method, path }) => method === 'GET' && path === `/teams/${team.id}`)).toHaveLength(1);
  },
);

test.each([
  { check: 'automatic reconciliation', retry: false },
  { check: 'explicit retry', retry: true },
])('archive $check leaves only Close when the exact team read returns not found', async ({ retry }) => {
  const archivePath = `${teamPath}/archive`;
  const laterPage = deferred();
  const laterPath = '/teams?limit=50&cursor=later';
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team], 'later') },
    {
      path: laterPath,
      delay: laterPage.promise,
      body: page([team, { ...team, id: 'another-team', name: 'U19' }]),
    },
    { path: archivePath, method: 'POST', failure: 'transport' },
    retry ? { path: teamPath, status: 503 } : missingTeam,
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  await act(async () => renderApp('/teams'));
  const opener = screen.getByRole('button', { name: 'Archive team U17' });
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(calls.some(({ path }) => path === laterPath)).toBe(true);
  opener.focus();
  await user.keyboard('{Enter}');
  const modal = screen.getByRole('dialog', { name: 'Archive team' });
  const dialog = within(modal);
  await user.tab();
  expect(dialog.getByRole('button', { name: 'Archive team' })).toHaveFocus();
  await user.keyboard('{Enter}');
  if (retry) {
    expect(await dialog.findByText(/The current team could not be checked/)).toBeVisible();
    expect(dialog.getByRole('button', { name: 'Check current team' })).toHaveFocus();
    routes.push(missingTeam);
    await user.keyboard('{Enter}');
  }

  await closeUnavailableTeam(modal, user, false);
  laterPage.resolve();
  expect(await screen.findByRole('cell', { name: 'U19' })).toBeVisible();
  expect(screen.queryByRole('cell', { name: 'U17' })).not.toBeInTheDocument();
  expect(calls.filter(({ path }) => path.startsWith(teamPath)).map(({ method }) => method)).toEqual(
    retry ? ['POST', 'GET', 'GET'] : ['POST', 'GET'],
  );
});

test.each([
  { method: 'POST', suffix: '/archive', opener: 'Archive team U17', title: 'Archive team', submit: 'Archive team' },
  { method: 'PATCH', suffix: '', opener: 'Rename U17', title: 'Rename U17', submit: 'Save name' },
  { method: 'PUT', suffix: '/coaches', opener: 'Edit coaches of U17', title: 'Coaches of U17', submit: 'Save coaches' },
])('a team-not-found response to $method leaves only Close and does not check again', async (operation) => {
  const path = `${teamPath}${operation.suffix}`;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: team },
    { path: `${teamPath}/coaches`, body: page([]) },
    { path: '/members', body: page([coach]) },
    {
      method: operation.method,
      path,
      status: 404,
      body: {
        type: 'https://herberger.app/problems/not-found',
        title: 'Not found.',
        detail: "This team doesn't exist. Reload the list to see the current state.",
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  const opener = await screen.findByRole('button', { name: operation.opener });
  opener.focus();
  await user.keyboard('{Enter}');
  const modal = screen.getByRole('dialog', { name: operation.title });
  const dialog = within(modal);
  if (operation.method === 'PUT') expect(await dialog.findByLabelText(coach.displayName)).toBeVisible();
  const submit = dialog.getByRole('button', { name: operation.submit });
  for (let tab = 0; tab < 5 && document.activeElement !== submit; tab++) await user.tab();
  expect(submit).toHaveFocus();
  const before = calls.length;
  await user.keyboard('{Enter}');

  await closeUnavailableTeam(modal, user, false);
  expect(calls.slice(before)).toEqual([expect.objectContaining({ method: operation.method, path })]);
});

test.each([504, 409])(
  'an unavailable archive check after %s blocks another submission until the active team is reviewed',
  async (status) => {
    const archivePath = `/teams/${team.id}/archive`;
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/teams', body: page([team]) },
      { method: 'POST', path: archivePath, status },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/teams');
    const opener = await screen.findByRole('button', { name: 'Archive team U17' });
    await user.click(opener);
    const openDialog = () => within(screen.getByRole('dialog', { name: 'Archive team', hidden: true }));
    const dialog = openDialog();
    routes.push({ path: `/teams/${team.id}`, status: 503 });
    await user.click(dialog.getByRole('button', { name: 'Archive team', hidden: true }));
    expect(await dialog.findByText(/The current team could not be checked/)).toBeVisible();
    expect(dialog.getByRole('button', { name: 'Check current team', hidden: true })).toHaveFocus();
    expect(dialog.queryByRole('button', { name: 'Archive team', hidden: true })).not.toBeInTheDocument();
    expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);

    await user.click(dialog.getByRole('button', { name: 'Cancel', hidden: true }));
    expect(opener).toHaveFocus();
    await user.keyboard('{Enter}');
    const reopened = openDialog();
    const latest = { ...team, name: 'U18', version: 4 };
    routes.push({ path: `/teams/${team.id}`, body: latest });
    await user.click(reopened.getByRole('button', { name: 'Check current team', hidden: true }));
    expect(await reopened.findByText(/The team is still active/)).toBeVisible();
    expect(reopened.getByText(/Archive U18\?/)).toBeVisible();
    expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);

    routes.push({ method: 'POST', path: archivePath, body: { ...latest, archived: true, version: 5 } });
    await user.keyboard('{Enter}');
    expect(await screen.findByText('U18 is archived.')).toBeVisible();
    expect(calls.filter(({ method }) => method === 'POST').map(({ headers }) => headers['If-Match'])).toEqual([
      '"2"',
      '"4"',
    ]);
  },
);

test.each([
  { method: 'PATCH', suffix: '', opener: 'Rename U17', title: 'Rename U17', save: 'Save name' },
  { method: 'PUT', suffix: '/coaches', opener: 'Edit coaches of U17', title: 'Coaches of U17', save: 'Save coaches' },
])('a pending $method stays with its editor even when Cancel and Escape are attempted', async (edit) => {
  const response = deferred();
  const path = `/teams/${team.id}${edit.suffix}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: '/members', body: page([coach]) },
    { path: `/teams/${team.id}/coaches`, body: page([]) },
    {
      method: edit.method,
      path,
      delay: response.promise,
      status: 503,
      body: { title: 'Unavailable', detail: 'The change was rejected. Try again.' },
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: edit.opener }));
  const modal = screen.getByRole('dialog', { name: edit.title });
  const dialog = within(modal);
  const field = await dialog.findByLabelText(edit.method === 'PATCH' ? 'New team name' : coach.displayName);
  if (edit.method === 'PATCH') {
    await user.clear(field);
    await user.type(field, 'Draft team');
  } else {
    await user.click(field);
  }
  await user.click(dialog.getByRole('button', { name: edit.save }));
  expect(dialog.getByRole('button', { name: 'Saving…' })).toHaveAttribute('aria-busy', 'true');
  const cancel = dialog.getByRole('button', { name: 'Cancel' });
  expect(cancel).toBeDisabled();
  await user.click(cancel);
  fireEvent(modal, new Event('cancel', { cancelable: true }));
  expect(modal).toBeInTheDocument();

  response.resolve();
  expect((await dialog.findByText('The change was rejected. Try again.')).closest('[role="alert"]')).not.toBeNull();
  if (edit.method === 'PATCH') expect(field).toHaveValue('Draft team');
  else expect(field).toBeChecked();
  expect(cancel).toBeEnabled();
  expect(calls.filter(({ method }) => method === edit.method)).toHaveLength(1);
});

test('a stalled rename confirms the current name without resubmitting', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { method: 'PATCH', path: `/teams/${team.id}`, delay: deferred().promise },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/teams'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Rename U17' })));
  const dialog = within(screen.getByRole('dialog', { name: 'Rename U17', hidden: true }));
  fireEvent.change(dialog.getByLabelText('New team name'), { target: { value: 'U18' } });
  await act(async () => fireEvent.click(dialog.getByRole('button', { name: 'Save name', hidden: true })));
  expect(dialog.getByRole('button', { name: 'Saving…', hidden: true })).toHaveAttribute('aria-disabled', 'true');
  const stalled = vi.mocked(fetch).mock.lastCall;
  routes.push({ path: `/teams/${team.id}`, body: { ...team, name: 'U18', version: 3 } });

  await act(async () => vi.advanceTimersByTimeAsync(5000));

  expect(stalled?.[1]?.signal?.aborted).toBe(true);
  expect(screen.queryByRole('dialog', { name: 'Rename U17', hidden: true })).not.toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent('The team is now called U18.');
  expect(screen.getByRole('cell', { name: 'U18' })).toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'PATCH')).toHaveLength(1);
});

test.each([{ failure: 'body' }, { status: 502, body: { title: 'Bad Gateway' } }] as const)(
  'a rename with an unconfirmed response (%j) checks a later-page team with one lookup',
  async (response) => {
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/teams', body: page([], 'later') },
      { path: /\/teams\?.*cursor=later$/, body: page([team]) },
      { method: 'PATCH', path: `/teams/${team.id}`, ...response },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    await act(async () => renderApp('/teams'));
    await user.click(screen.getByRole('button', { name: 'Load more' }));
    await user.click(await screen.findByRole('button', { name: 'Rename U17' }));
    const dialog = within(screen.getByRole('dialog', { name: 'Rename U17' }));
    const name = dialog.getByLabelText('New team name');
    await user.clear(name);
    await user.type(name, 'U18');
    const start = calls.length;
    routes.push({ path: `/teams/${team.id}`, body: { ...team, name: 'U18', version: 3 } });
    await user.click(dialog.getByRole('button', { name: 'Save name', hidden: true }));
    expect(await screen.findByText('The team is now called U18.')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'U18' })).toBeInTheDocument();
    expect(calls.filter(({ method }) => method === 'PATCH')).toHaveLength(1);
    expect(
      calls
        .slice(start)
        .filter(({ method }) => method === 'GET')
        .map(({ path }) => path),
    ).toEqual([`/teams/${team.id}`]);
  },
);

test('a dropped coach save keeps the draft when current assignments do not match', async () => {
  const path = `/teams/${team.id}/coaches`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: '/members', body: page([coach]) },
    { path, body: page([]) },
    { method: 'PUT', path, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17' }));
  const choice = await dialog.findByLabelText(coach.displayName);
  await user.click(choice);
  const save = dialog.getByRole('button', { name: 'Save coaches', hidden: true });
  const start = calls.length;
  routes.push(
    { path: `/teams/${team.id}`, body: team },
    { path, body: page([], 'next') },
    { path: /\/coaches\?.*cursor=next$/, body: page([{ memberId: 'other', displayName: 'Other Coach' }]) },
  );
  await user.click(save);
  expect(await dialog.findByText(/The save could not be confirmed/)).toBeInTheDocument();
  expect(dialog.getByText(/Current coaches: Other Coach.*Your edits are still here/)).toBeInTheDocument();
  expect(save).toHaveFocus();
  expect(choice).toBeChecked();
  expect(
    calls
      .slice(start)
      .filter(({ method }) => method === 'GET')
      .map(({ path }) => path),
  ).toEqual([`/teams/${team.id}`, `${path}?limit=50`, `${path}?limit=50&cursor=next`, `/teams/${team.id}`]);
  expect(calls.filter(({ method }) => method === 'PUT')).toHaveLength(1);
});

test('coach picker retries a failed load and preserves choices across member pages', async () => {
  let finish = () => {};
  const delay = new Promise<void>((resolve) => {
    finish = resolve;
  });

  const later = { ...coach, id: '00000000-0000-0000-0000-000000000003', displayName: 'Pat Later' };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: `/teams/${team.id}/coaches`, body: page([]) },
    { path: '/members', status: 503, body: { title: 'Unavailable', status: 503 }, delay },
    { method: 'PUT', path: `/teams/${team.id}/coaches`, body: { ...team, version: 3 } },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  expect(await dialog.findByText('Loading eligible members…')).toBeInTheDocument();
  expect(dialog.getByRole('button', { name: 'Save coaches', hidden: true })).toBeDisabled();
  finish();
  expect(await dialog.findByText(/Eligible members could not be loaded/)).toBeInTheDocument();

  routes.push(
    { path: '/members', body: page([coach], 'next') },
    { path: /\/members\?.*cursor=next/, body: page([later]) },
  );
  await user.click(dialog.getByRole('button', { name: 'Retry members', hidden: true }));
  await user.click(await dialog.findByLabelText(coach.displayName));
  await user.click(dialog.getByRole('button', { name: 'Load more members', hidden: true }));
  await user.click(await dialog.findByLabelText(later.displayName));
  expect(dialog.getByLabelText(coach.displayName)).toBeChecked();
  await user.click(dialog.getByRole('button', { name: 'Save coaches', hidden: true }));

  expect(calls.some(({ path }) => path.includes('eligibleForCoaching=true') && path.includes('cursor=next'))).toBe(
    true,
  );
  expect(calls.find(({ method }) => method === 'PUT')?.body).toEqual({ memberIds: [coach.id, later.id] });
});

test.each([401, 403])('coach picker denial (%i) clears loaded choices and removes retry', async (status) => {
  const pending = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: `/teams/${team.id}/coaches`, body: page([]) },
    { path: '/members', body: page([coach], 'next') },
    { path: /\/members\?.*cursor=next$/, status, delay: pending.promise },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  const choice = await dialog.findByLabelText(coach.displayName);
  await user.click(choice);
  await user.click(dialog.getByRole('button', { name: 'Load more members', hidden: true }));
  if (status === 403) await user.tab({ shift: true });
  expect(status === 403 ? choice : dialog.getByRole('button', { name: 'Loading…', hidden: true })).toHaveFocus();
  await act(async () => pending.resolve());

  const alert = dialog.getByText(/view eligible members/, { selector: '[role="alert"]' });
  expect(alert).toHaveFocus();
  expect(alert).toHaveTextContent(status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators');
  expect(dialog.queryByLabelText(coach.displayName)).not.toBeInTheDocument();
  expect(dialog.queryByRole('button', { name: /retry members|load more members/i, hidden: true })).toBeNull();
  expect(dialog.getByRole('button', { name: 'Save coaches', hidden: true })).toBeDisabled();
  expect(calls.filter(({ path }) => path.includes('cursor=next'))).toHaveLength(1);
});

test.each([
  { opener: 'Rename U17', submit: 'Save name', method: 'PATCH', suffix: '' },
  { opener: 'Edit coaches of U17', submit: 'Save coaches', method: 'PUT', suffix: '/coaches' },
  { opener: 'Archive team U17', submit: 'Archive team', method: 'POST', suffix: '/archive' },
])('a team verification rejection retains the $submit dialog without checking or replaying', async (operation) => {
  const path = `/teams/${team.id}`;
  const rejection = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path, body: team },
    { path: `${path}/coaches`, body: page([]) },
    { path: '/members', body: page([coach]) },
    {
      path: `${path}${operation.suffix}`,
      method: operation.method,
      status: 403,
      body: verificationProblem,
      delay: rejection.promise,
    },
  ]);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: operation.opener }));
  const dialog = within(await screen.findByRole('dialog', { hidden: true }));
  const draft = dialog.queryByLabelText('New team name');
  if (draft !== null) await user.type(draft, ' draft');
  const choice = operation.method === 'PUT' ? await dialog.findByLabelText(coach.displayName) : null;
  if (choice !== null) await user.click(choice);
  const submit = dialog.getByRole('button', { name: operation.submit, hidden: true });
  const before = calls.length;
  await user.click(submit);
  await act(async () => rejection.resolve());
  expect(await dialog.findByText(verificationProblem.detail)).toBeVisible();
  expect(submit).toBeEnabled();
  if (draft !== null) expect(draft).toHaveValue('U17 draft');
  if (choice !== null) expect(choice).toBeChecked();
  expect(calls.slice(before)).toEqual([
    expect.objectContaining({ method: operation.method, path: `${path}${operation.suffix}` }),
  ]);
});

test.each([
  { operation: 'load assignments', status: 401 },
  { operation: 'rename', status: 403 },
  { operation: 'save coaches', status: 401 },
  { operation: 'archive', status: 403 },
])('a denied team check stops $operation ($status) without repeating it', async ({ operation, status }) => {
  const teamPath = `/teams/${team.id}`;
  const coachPath = `${teamPath}/coaches`;
  const rename = operation === 'rename';
  const archive = operation === 'archive';
  const loading = operation === 'load assignments';
  const opener = rename ? 'Rename U17' : archive ? 'Archive team U17' : 'Edit coaches of U17';
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: team },
    { path: coachPath, ...(loading ? { status } : { body: page([]) }) },
    { path: '/members', body: page([coach]) },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: opener }));
  const dialog = within(await screen.findByRole('dialog', { hidden: true }));
  if (!loading) {
    if (rename) {
      await user.type(dialog.getByLabelText('New team name'), ' draft');
    } else if (!archive) {
      await user.click(await dialog.findByLabelText(coach.displayName));
    }
    routes.push(
      { path: teamPath, status },
      rename
        ? { path: teamPath, method: 'PATCH', status: 409, body: archivedConflict }
        : { path: archive ? `${teamPath}/archive` : coachPath, method: archive ? 'POST' : 'PUT', failure: 'transport' },
    );
    await user.click(
      dialog.getByRole('button', {
        name: rename ? 'Save name' : archive ? 'Archive team' : 'Save coaches',
        hidden: true,
      }),
    );
  }

  const notice = await dialog.findByText(
    status === 401 ? /Your session is no longer valid/ : /Ask one of the club’s administrators/,
  );
  expect(notice).toHaveAttribute('role', 'alert');
  expect(notice).not.toHaveTextContent(/try again/i);
  expect(
    dialog.queryByRole('button', { name: /retry assignments|check current team|save|archive team/i, hidden: true }),
  ).toBeNull();
  expect(dialog.getByText(rename ? 'Rename team' : archive ? 'Archive team' : 'Edit coaches')).toBeInTheDocument();
  expect(dialog.queryByText(/U17|Nothing is deleted/)).toBeNull();
  expect(dialog.queryByLabelText('New team name')).toBeNull();
  expect(dialog.queryByLabelText(coach.displayName)).toBeNull();
  const close = dialog.getByRole('button', { name: 'Close', hidden: true });
  expect(close).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
  expect(calls.filter(({ method }) => method !== 'GET')).toHaveLength(loading ? 0 : 1);
});

test('a stalled later assignment page is cancelled and retry saves the complete snapshot', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const stalled = deferred();
  const later = { ...coach, id: '00000000-0000-0000-0000-000000000003', displayName: 'Pat Later' };
  const coachesPath = `/teams/${team.id}/coaches`;
  const laterAssignments = /\/coaches\?.*cursor=next/;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: `/teams/${team.id}`, body: team },
    { path: coachesPath, body: page([{ memberId: coach.id }], 'next') },
    { path: laterAssignments, body: page([]), delay: stalled.promise },
    { path: '/members', body: page([coach], 'more') },
    { path: /\/members\?.*cursor=more/, body: page([later]) },
    { method: 'PUT', path: coachesPath, body: { ...team, version: 3 } },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/teams'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Edit coaches of U17' })));
  const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17', hidden: true }));
  expect(dialog.getByText('Loading assigned coaches…')).toBeInTheDocument();
  expect(calls.at(-1)?.path).toMatch(laterAssignments);
  const stalledRequest = vi.mocked(fetch).mock.lastCall;
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(stalledRequest?.[1]?.signal?.aborted).toBe(true);
  expect(dialog.getByText(/The assigned coaches could not be loaded/)).toBeInTheDocument();
  expect(dialog.getByRole('button', { name: 'Save coaches', hidden: true })).toBeDisabled();

  routes.push({ path: laterAssignments, body: page([{ memberId: later.id }]) });
  await act(async () => fireEvent.click(dialog.getByRole('button', { name: 'Retry assignments', hidden: true })));
  await act(async () => stalled.resolve());
  expect(dialog.getByLabelText(coach.displayName)).toBeChecked();
  const more = dialog.getByRole('button', { name: 'Load more members', hidden: true });
  more.focus();
  await act(async () => fireEvent.click(more));
  expect(dialog.getByLabelText(coach.displayName)).toBeChecked();
  expect(dialog.getByLabelText(later.displayName)).toBeChecked();
  expect(dialog.getByText('1 more item loaded. 2 shown. No more items.')).toHaveAttribute('aria-live', 'polite');
  await act(async () => fireEvent.click(dialog.getByRole('button', { name: 'Save coaches', hidden: true })));
  expect(calls.find(({ method }) => method === 'PUT')?.body).toEqual({ memberIds: [coach.id, later.id] });
});

test('initial coach editing requires a stable roster and saves against its exact version', async () => {
  const later = { ...coach, id: 'other', displayName: 'Other Coach' };
  const teamPath = `/teams/${team.id}`;
  const path = `${teamPath}/coaches`;
  const laterPage = /\/coaches\?.*cursor=next$/;
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: team },
    { path, body: page([{ memberId: coach.id }], 'next') },
    { path: laterPage, body: page([{ memberId: later.id }]), delay: pending.promise },
    { path: '/members', body: page([coach, later]) },
    { method: 'PUT', path, body: { ...team, version: 4 } },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17' }));
  expect(calls.at(-1)?.path).toMatch(laterPage);
  routes.push({ path: teamPath, body: { ...team, version: 3 } });
  await act(async () => pending.resolve());
  expect(await dialog.findByRole('alert')).toHaveTextContent('The team changed while assignments were loading.');
  expect(dialog.getByRole('button', { name: 'Save coaches' })).toBeDisabled();
  expect(dialog.queryByLabelText(coach.displayName)).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'PUT')).toHaveLength(0);

  routes.push({ path, body: page([{ memberId: later.id }]) });
  await user.click(dialog.getByRole('button', { name: 'Retry assignments' }));
  expect(await dialog.findByLabelText(coach.displayName)).not.toBeChecked();
  expect(dialog.getByLabelText(later.displayName)).toBeChecked();
  await user.click(dialog.getByRole('button', { name: 'Save coaches' }));
  expect(await screen.findByText('The coaches of U17 are saved.')).toBeInTheDocument();
  const put = calls.find(({ method }) => method === 'PUT');
  expect(put?.headers['If-Match']).toBe('"3"');
  expect(put?.body).toEqual({ memberIds: [later.id] });
});

test('a mixed roster cannot confirm a lost coach save even when it appears to match the draft', async () => {
  const teamPath = `/teams/${team.id}`;
  const path = `${teamPath}/coaches`;
  const laterPage = /\/coaches\?.*cursor=next$/;
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([team]) },
    { path: teamPath, body: team },
    { path, body: page([]) },
    { path: '/members', body: page([coach]) },
    { method: 'PUT', path, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17' }));
  const choice = await dialog.findByLabelText(coach.displayName);
  await user.click(choice);
  routes.push(
    { path, body: page([{ memberId: coach.id }], 'next') },
    { path: laterPage, body: page([]), delay: pending.promise },
  );
  await user.click(dialog.getByRole('button', { name: 'Save coaches' }));
  expect(calls.at(-1)?.path).toMatch(laterPage);
  routes.push({ path: teamPath, body: { ...team, version: 3 } });
  await act(async () => pending.resolve());
  expect(await dialog.findByText(/The save could not be confirmed because the team changed/)).toBeInTheDocument();
  const save = dialog.getByRole('button', { name: 'Save coaches' });
  expect(save).toHaveAttribute('aria-disabled', 'true');
  expect(choice).toBeChecked();
  expect(calls.filter(({ method }) => method === 'PUT')).toHaveLength(1);

  routes.push({ path, body: page([{ memberId: 'other', displayName: 'Other Coach' }]) });
  await user.click(dialog.getByRole('button', { name: 'Check current team' }));
  expect(await dialog.findByText(/Current coaches: Other Coach.*Your edits are still here/)).toBeInTheDocument();
  expect(choice).toBeChecked();
  expect(save).toHaveAttribute('aria-disabled', 'false');
  expect(calls.filter(({ method }) => method === 'PUT')).toHaveLength(1);
  routes.push({ method: 'PUT', path, body: { ...team, version: 4 } });
  await user.click(save);
  expect(await screen.findByText('The coaches of U17 are saved.')).toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'PUT').map(({ headers }) => headers['If-Match'])).toEqual([
    '"2"',
    '"3"',
  ]);
});

test.each([false, true])(
  'a matching roster confirms a lost save only for an actual replacement (%s)',
  async (replaced) => {
    const teamPath = `/teams/${team.id}`;
    const path = `${teamPath}/coaches`;
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/teams', body: page([team]) },
      { path: teamPath, body: team },
      { path, body: page([{ memberId: coach.id, displayName: coach.displayName }]) },
      { path: '/members', body: page([coach]) },
      { method: 'PUT', path, failure: 'transport' },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/teams');
    await user.click(await screen.findByRole('button', { name: 'Edit coaches of U17' }));
    const dialog = within(screen.getByRole('dialog', { name: 'Coaches of U17' }));
    const choice = await dialog.findByLabelText(coach.displayName);
    await user.click(choice);
    const after = { ...team, version: 3, coachAssignmentVersion: replaced ? 3 : 2 };
    routes.push({ path: teamPath, body: after }, { path, body: page([]) });
    await user.click(dialog.getByRole('button', { name: 'Save coaches' }));

    if (replaced) {
      expect(await screen.findByText('The coaches of U17 are saved.')).toBeInTheDocument();
    } else {
      expect(await dialog.findByText(/The save could not be confirmed/)).toBeInTheDocument();
      expect(dialog.getByText(/Current coaches: none.*Your edits are still here/)).toBeInTheDocument();
      expect(choice).not.toBeChecked();
      expect(screen.queryByText('The coaches of U17 are saved.')).not.toBeInTheDocument();
    }
    expect(calls.filter(({ method }) => method === 'PUT')).toHaveLength(1);
  },
);
