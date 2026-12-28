import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import {
  administrator,
  deferred,
  fakeApi,
  page,
  unexpectedMessage,
  unexpectedProblem,
  type FakeRoute,
} from '../../test/fakeApi';
import { expectModalDenial, renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.useRealTimers();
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
  await act(async () => renderApp('/members'));
  expect(screen.getByText(/There are no members yet\. Invite someone/)).toBeInTheDocument();
});

test('a pending next-page denial withdraws an open member revocation', async () => {
  const next = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach], 'next') },
    { path: /\/members\?.*cursor=next$/, status: 401, delay: next.promise },
  ]);
  const user = userEvent.setup();
  await act(async () => renderApp('/members'));
  expect(screen.getByRole('cell', { name: coach.displayName })).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(calls.at(-1)?.path).toMatch(/cursor=next$/);
  await user.click(screen.getByRole('button', { name: `Revoke access for ${coach.displayName}` }));
  const dialog = () => screen.queryByRole('dialog', { name: 'Revoke access', hidden: true });
  expect(dialog()).toHaveTextContent(coach.displayName);

  await act(async () => next.resolve());
  expect(dialog()).not.toBeInTheDocument();
  expect(screen.queryByText(coach.displayName)).not.toBeInTheDocument();
  const guidance = within(screen.getByRole('main')).getByRole('alert');
  expect(within(guidance).getByRole('link', { name: 'Sign in again' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'All members' })).toHaveFocus();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(0);
});

test.each(['committed', 'unconfirmed', 'checking'])(
  'a member change (%s) cannot override a confirmed pagination denial',
  async (result) => {
    const next = deferred();
    const late = deferred();
    const path = `/members/${coach.id}`;
    const updated = { ...coach, version: coach.version + 1, isAdministrator: true };
    const calls = fakeApi([
      { path: '/me', body: administrator },
      { path: '/members', body: page([coach], 'next') },
      { path: /\/members\?.*cursor=next$/, status: 403, delay: next.promise },
      {
        method: 'PATCH',
        path,
        ...(result === 'committed' ? { body: updated } : { failure: 'transport' }),
        ...(result === 'checking' ? {} : { delay: late.promise }),
      },
      { path, body: updated, delay: late.promise },
    ]);
    const user = userEvent.setup();
    await act(async () => renderApp('/members'));
    await user.click(screen.getByRole('button', { name: 'Load more' }));
    expect(calls.at(-1)?.path).toMatch(/cursor=next$/);
    await user.click(screen.getByRole('button', { name: `Grant administrator access for ${coach.displayName}` }));
    await act(async () => next.resolve());
    const guidance = within(screen.getByRole('main')).getByRole('alert');
    expect(guidance).toHaveTextContent('Ask one of the club’s administrators');
    expect(guidance).toHaveFocus();

    await act(async () => late.resolve());
    expect(guidance).not.toHaveTextContent(coach.displayName);
    expect(guidance).toHaveFocus();
    expect(screen.queryByText(new RegExp(coach.displayName))).not.toBeInTheDocument();
    expect(screen.queryByText(/could not be confirmed/i)).not.toBeInTheDocument();
    expect(calls.filter((call) => call.path === path).map((call) => call.method)).toEqual(
      result === 'checking' ? ['PATCH', 'GET'] : ['PATCH'],
    );
  },
);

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
  await act(async () => renderApp('/members'));
  expect(screen.getByRole('cell', { name: coach.displayName })).toBeVisible();
  await user.type(screen.getByLabelText('Email address'), 'new@example.org');
  await user.type(screen.getByLabelText('Name'), 'New Member');
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Invitation email queued for new@example.org.');
  expect(screen.getByRole('cell', { name: 'New Member' })).toBeInTheDocument();
  const post = calls.find((c) => c.method === 'POST');
  expect(post?.headers['X-XSRF-TOKEN']).toBe('token-1');
  expect(post?.body).toMatchObject({ email: 'new@example.org', displayName: 'New Member', isAdministrator: false });

  const more = screen.getByRole('button', { name: 'Load more' });
  await user.click(more);
  expect(await screen.findByText('0 more items loaded. 2 shown.')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Revoke access for New Member' })).toBeInTheDocument();
  expect(within(screen.getByRole('row', { name: /^New Member / })).getByRole('cell', { name: 'Active' })).toBeVisible();
  expect(more).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('row', { name: /^Last member / })).toHaveFocus();
});

test.each(['committed', 'unavailable', 'pre-existing', 'dropped'] as const)(
  'an unconfirmed invitation checks the original creation ID (%s)',
  async (firstCheck) => {
    const id = '00000000-0000-4000-8000-000000000003';
    const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
    const invited = { ...coach, id, status: 'invited', version: 1 };
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/members', body: page(firstCheck === 'pre-existing' ? [{ ...invited, id: coach.id }] : []) },
      { method: 'POST', path: '/members/invitations', status: 201, failure: 'body' },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    await act(async () => renderApp('/members'));
    if (firstCheck === 'pre-existing') expect(screen.getByRole('cell', { name: coach.email })).toBeVisible();
    else expect(screen.getByText(/There are no members yet/)).toBeVisible();
    routes.push(
      firstCheck === 'unavailable'
        ? { path: `/members/${id}`, status: 503 }
        : firstCheck === 'committed'
          ? { path: `/members/${id}`, body: invited }
          : { path: `/members/${id}`, status: 404 },
    );
    const email = screen.getByLabelText('Email address');
    await user.type(email, coach.email);
    await user.type(screen.getByLabelText('Name'), coach.displayName);
    await user.click(screen.getByRole('button', { name: 'Send invitation' }));

    if (firstCheck !== 'committed') {
      expect(await screen.findByRole('alert')).toHaveTextContent(
        firstCheck === 'unavailable' ? 'The check is unavailable' : 'The submission was not found yet',
      );
      expect(email).toHaveValue(coach.email);
      await user.type(email, '.uk');
      expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
      if (firstCheck === 'dropped') {
        routes.push({ method: 'POST', path: '/members/invitations', status: 201, body: invited });
        const retry = screen.getByRole('button', { name: 'Retry invitation' });
        retry.focus();
        await user.keyboard('{Enter}');
        expect(screen.getByRole('button', { name: 'Send invitation' })).toHaveFocus();
      } else {
        if (firstCheck === 'unavailable') expect(screen.queryByRole('button', { name: 'Retry invitation' })).toBeNull();
        routes.push({ path: `/members/${id}`, body: invited });
        await user.click(screen.getByRole('button', { name: 'Check invitation' }));
      }
    }
    expect(await screen.findByText(`Invitation email queued for ${coach.email}.`)).toBeInTheDocument();
    expect(email).toHaveValue(firstCheck === 'committed' ? '' : `${coach.email}.uk`);
    const submission = { creationId: id, email: coach.email, displayName: coach.displayName, isAdministrator: false };
    expect(calls.filter(({ method }) => method === 'POST').map(({ body }) => body)).toEqual(
      firstCheck === 'dropped' ? [submission, submission] : [submission],
    );
    random.mockRestore();
  },
);

test.each([false, true])(
  'an invitation retry conflict is final after a confirmed miss (edited draft: %s)',
  async (edited) => {
    const id = '00000000-0000-4000-8000-000000000003';
    const correctedId = '00000000-0000-4000-8000-000000000004';
    const corrected = { ...coach, id: correctedId, email: 'new@example.org' };
    const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id).mockReturnValueOnce(correctedId);
    const conflict =
      'This invitation conflicts with an existing member. Find them in the member list or use a different email address.';
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/members', body: page([coach]) },
      { method: 'POST', path: '/members/invitations', status: 502 },
      { path: `/members/${id}`, status: 404 },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/members');
    const email = await screen.findByLabelText('Email address');
    await user.type(email, coach.email);
    const name = screen.getByLabelText('Name');
    await user.type(name, coach.displayName);
    const submit = screen.getByRole('button', { name: 'Send invitation' });
    await user.click(submit);
    const retry = await screen.findByRole('button', { name: 'Retry invitation' });
    routes.push(
      {
        method: 'POST',
        path: '/members/invitations',
        status: 409,
        body: {
          type: 'https://herberger.app/problems/conflict',
          title: 'This change conflicts with the current state.',
          status: 409,
          detail: conflict,
        },
      },
      { path: `/members/${id}`, status: 503 },
    );
    retry.focus();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('alert')).toHaveTextContent('The check is unavailable');
    const check = screen.getByRole('button', { name: 'Check invitation' });
    expect(check).toHaveFocus();
    expect(submit).toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByRole('button', { name: 'Retry invitation' })).not.toBeInTheDocument();
    const response = deferred();
    routes.push({ path: `/members/${id}`, status: 404, delay: response.promise });
    if (edited) {
      await user.clear(email);
      await user.type(email, corrected.email);
      check.focus();
    }
    await user.keyboard('{Enter}');
    expect(check).toHaveAttribute('aria-busy', 'true');
    if (edited) await user.click(email);
    await act(async () => response.resolve());
    const alert = screen.getByRole('alert');
    expect(alert).toHaveAttribute('aria-live', 'assertive');
    expect(check).not.toBeInTheDocument();
    if (edited) {
      expect(alert).toHaveTextContent(/^The earlier submission was rejected\. Review and submit the current draft\.$/);
      expect(email).toHaveValue(corrected.email);
      expect(email).toHaveAttribute('aria-invalid', 'false');
      expect(email).not.toHaveAttribute('aria-describedby');
      expect(email).toHaveFocus();
    } else {
      expect(alert).toHaveTextContent(conflict);
      expect(email).toHaveValue(coach.email);
      expect(email).toHaveAttribute('aria-invalid', 'true');
      expect(submit).toHaveFocus();
      await user.clear(email);
      await user.type(email, corrected.email);
    }
    expect(name).toHaveValue(coach.displayName);
    expect(submit).toHaveAttribute('aria-disabled', 'false');
    const posts = () => calls.filter(({ method }) => method === 'POST').map(({ body }) => body);
    const original = { creationId: id, email: coach.email, displayName: coach.displayName, isAdministrator: false };
    expect(posts()).toEqual([original, original]);
    routes.push({ method: 'POST', path: '/members/invitations', status: 201, body: corrected });
    await user.click(submit);
    expect(await screen.findByRole('cell', { name: corrected.email })).toBeInTheDocument();
    expect(posts()).toEqual([original, original, { ...original, creationId: corrected.id, email: corrected.email }]);
    random.mockRestore();
  },
);

test('a denied invitation lookup retains the draft and prevents checking or retrying the submission', async () => {
  const id = '00000000-0000-4000-8000-000000000003';
  const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
  const path = `/members/${id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    { method: 'POST', path: '/members/invitations', failure: 'body' },
    { path, status: 404 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/members');
  const email = await screen.findByLabelText('Email address');
  await user.type(email, coach.email);
  await user.type(screen.getByLabelText('Name'), coach.displayName);
  await user.click(screen.getByRole('button', { name: 'Send invitation' }));
  expect(await screen.findByRole('button', { name: 'Retry invitation' })).toBeVisible();

  routes.push({ path, status: 401 });
  await user.click(screen.getByRole('button', { name: 'Check invitation' }));
  const notice = await screen.findByText(/The submission could not be confirmed/);
  expect(notice).toHaveTextContent('Sign in again');
  expect(notice).toHaveFocus();
  expect(email).toHaveValue(coach.email);
  expect(screen.queryByRole('button', { name: /send|check|retry invitation/i })).toBeNull();
  expect(screen.queryByText(/Invitation email queued/)).toBeNull();
  expect(calls.filter((call) => call.method === 'POST').map((call) => call.body)).toEqual([
    expect.objectContaining({ creationId: id, email: coach.email }),
  ]);
  expect(calls.filter((call) => call.path === path)).toHaveLength(2);
  random.mockRestore();
});

test.each(['complete', 'stalled'])('a denied member status check with a %s body removes row actions', async (body) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const path = `/members/${coach.id}`;
  const pending = deferred();
  const arrives = deferred();
  const other = { ...coach, id: 'other', displayName: 'Lee Coach', email: 'lee@example.org' };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach, other]) },
    { method: 'PATCH', path, failure: 'body' },
    {
      path,
      status: 403,
      body: { title: 'Forbidden', contact: 'Ada Admin' },
      delay: arrives.promise,
      ...(body === 'stalled' && { bodyDelay: pending.promise }),
    },
  ]);
  await act(async () => renderApp('/members'));
  await act(async () =>
    fireEvent.click(screen.getByRole('button', { name: 'Grant administrator access for Cole Coach' })),
  );
  fireEvent.click(screen.getByRole('button', { name: 'Revoke access for Lee Coach' }));
  const dialog = screen.getByRole('dialog', { name: 'Revoke access' });
  await act(async () => arrives.resolve());
  if (body === 'stalled') await act(async () => vi.advanceTimersByTimeAsync(5000));
  const feedback = expectModalDenial(dialog, /The member change could not be confirmed/);
  expect(feedback.getByText(/The member change could not be confirmed/)).not.toHaveTextContent('Cole Coach');
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  const row = within(screen.getByRole('row', { name: /^Cole Coach / }));
  const notice = row.getByRole('alert');
  expect(notice).toHaveTextContent('could not be confirmed');
  expect(notice).toHaveTextContent(
    body === 'stalled' ? 'Ask one of the club’s administrators' : 'Ask Ada Admin, one of the club’s administrators',
  );
  expect(row.queryByRole('button')).toBeNull();
  expect(row.getByRole('cell', { name: 'No' })).toBeVisible();
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
  await act(async () => pending.resolve());
  expect(calls.filter((call) => call.path === path).map((call) => call.method)).toEqual(['PATCH', 'GET']);
});

test.each([
  { button: 'Grant administrator access for Cole Coach', suffix: '', method: 'PATCH', status: 401 },
  { button: 'Revoke access for Cole Coach', suffix: '/revoke', method: 'POST', status: 403 },
  { button: 'Invite again Cole Coach', suffix: '/reinvite', method: 'POST', status: 403 },
])(
  'a denied $method $suffix submission removes repeat actions without checking or claiming success',
  async ({ button, suffix, method, status }) => {
    const response = deferred();
    const path = `/members/${coach.id}`;
    const member = suffix === '/reinvite' ? { ...coach, status: 'revoked' } : coach;
    const calls = fakeApi([
      { path: '/me', body: administrator },
      { path: '/members', body: page([member]) },
      { path: `${path}${suffix}`, method, status, delay: response.promise },
    ]);
    const user = userEvent.setup();
    renderApp('/members');
    await user.click(await screen.findByRole('button', { name: button }));
    if (suffix === '/revoke') {
      const dialog = within(screen.getByRole('dialog', { name: 'Revoke access' }));
      await user.click(dialog.getByRole('button', { name: 'Revoke access' }));
    }
    await act(async () => response.resolve());

    const row = within(screen.getByRole('row', { name: /^Cole Coach / }));
    const notice = await row.findByRole('alert');
    expect(notice).toHaveTextContent('The member change was denied.');
    expect(notice).toHaveTextContent(status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators');
    expect(row.queryByRole('button')).toBeNull();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'All members' })).toHaveFocus();
    expect(screen.getByRole('status')).toBeEmptyDOMElement();
    expect(calls.filter((call) => call.path.startsWith(path)).map((call) => call.method)).toEqual([method]);
  },
);

test('a rejected invitation announces and associates the email correction', async () => {
  const correction = 'This invitation conflicts with an existing member. Use a different email address.';
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    {
      method: 'POST',
      path: '/members/invitations',
      status: 409,
      body: { title: 'Conflict', detail: correction },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  const email = await screen.findByLabelText('Email address');
  await user.type(email, 'taken@example.org');
  await user.type(screen.getByLabelText('Name'), 'Someone{Enter}');
  const alert = screen.getByRole('alert');
  await vi.waitFor(() => expect(alert).toHaveTextContent(correction));
  expect(email).toHaveAttribute('aria-invalid', 'true');
  expect(email).toHaveAccessibleDescription(correction);

  await user.type(email, 'x');
  expect(email).toHaveFocus();
  expect(email).toHaveAttribute('aria-invalid', 'false');
  expect(email).not.toHaveAttribute('aria-describedby');
  expect(alert).toBeEmptyDOMElement();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test.each([false, true])(
  'a delayed invitation rejection announces one result (both fields edited: %s)',
  async (both) => {
    const response = deferred();
    const calls = fakeApi([
      { path: '/me', body: administrator },
      { path: '/members', body: page([]) },
      {
        method: 'POST',
        path: '/members/invitations',
        status: 400,
        delay: response.promise,
        body: {
          title: 'Validation failed',
          errors: {
            email: ['Enter a valid email address.'],
            displayName: ['Enter the member’s name.'],
          },
        },
      },
    ]);
    const user = userEvent.setup();
    renderApp('/members');
    const email = await screen.findByLabelText('Email address');
    const name = screen.getByLabelText('Name');
    await user.type(email, 'taken{Enter}');
    expect(screen.getByRole('button', { name: /Queueing/ })).toHaveAttribute('aria-busy', 'true');
    if (both) await user.type(name, 'Someone');
    await user.type(email, '@example.org');
    await act(async () => response.resolve());

    expect(email).toHaveFocus();
    expect(email).toHaveAttribute('aria-invalid', 'false');
    expect(email).not.toHaveAttribute('aria-describedby');
    expect(screen.getByRole('button', { name: 'Send invitation' })).toHaveAttribute('aria-busy', 'false');
    const alert = screen.getByRole('alert');
    expect(alert).toHaveAttribute('aria-live', 'assertive');
    expect(alert).not.toHaveTextContent('Enter a valid email address.');
    if (both) {
      expect(alert).toHaveTextContent(/^The earlier submission was rejected\. Review and submit the current draft\.$/);
    } else {
      expect(name).toHaveAccessibleDescription('Enter the member’s name.');
      expect(alert).toHaveTextContent(/^Enter the member’s name\.$/);
      await user.type(name, 'Someone');
      expect(name).toHaveFocus();
      expect(alert).toBeEmptyDOMElement();
    }
    expect(name).toHaveAttribute('aria-invalid', 'false');
    expect(name).not.toHaveAttribute('aria-describedby');
    expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
  },
);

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

test('removing administrator access writes only on confirmation and restores keyboard focus', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([{ ...coach, isAdministrator: true }]) },
    { method: 'PATCH', path: `/members/${coach.id}`, body: { ...coach, version: 4 } },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  const remove = await screen.findByRole('button', { name: 'Remove administrator access for Cole Coach' });
  const patches = () => calls.filter(({ method }) => method === 'PATCH');
  const open = async () => {
    await user.click(remove);
    const dialog = screen.getByRole('dialog', { name: 'Remove administrator access' });
    expect(dialog).toHaveTextContent(
      'Cole Coach will lose club-administration access but retain member access and existing team assignments.',
    );
    expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
    expect(patches()).toHaveLength(0);
    return dialog;
  };

  await user.click(within(await open()).getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(remove).toHaveFocus();
  expect(patches()).toHaveLength(0);

  fireEvent(await open(), new Event('cancel', { cancelable: true }));
  await vi.waitFor(() => expect(remove).toHaveFocus());
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(patches()).toHaveLength(0);

  await user.click(within(await open()).getByRole('button', { name: 'Remove administrator access' }));
  expect(await screen.findByText('Cole Coach no longer has administrator access.')).toBeVisible();
  expect(screen.getByRole('button', { name: 'Grant administrator access for Cole Coach' })).toHaveFocus();
  expect(patches()).toEqual([
    expect.objectContaining({
      path: `/members/${coach.id}`,
      body: { isAdministrator: false },
      headers: expect.objectContaining({ 'If-Match': '"3"' }),
    }),
  ]);
});

test('more members load on request', async () => {
  const second = { ...coach, id: '00000000-0000-0000-0000-000000000009', displayName: 'Second Page' };
  fakeApi([
    { path: '/me', body: administrator },
    { path: /^\/members\?limit=50$/, body: page([coach], 'next') },
    { path: /cursor=next/, body: page([second]) },
  ]);
  const user = userEvent.setup();
  await act(async () => renderApp('/members'));
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(await screen.findByText('Second Page')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
});

test('a rejected reinvitation explains what happened and what to do next', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([{ ...coach, status: 'revoked' }]) },
    { method: 'POST', path: `/members/${coach.id}/reinvite`, status: 500, body: unexpectedProblem },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Invite again Cole Coach' }));
  expect(await screen.findByText(unexpectedMessage)).toBeVisible();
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
  expect(screen.getByRole('button', { name: 'Grant administrator access for Cole Coach' })).toHaveFocus();
  await user.keyboard('{Tab}');
  expect(screen.getByRole('button', { name: 'Revoke access for Cole Coach' })).toHaveFocus();
});

test.each([false, true])(
  'an unconfirmed action restores its replacement only if focus stays on the row: %s',
  async (moveAway) => {
    const response = deferred();
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/members', body: page([coach]) },
      { method: 'PATCH', path: `/members/${coach.id}`, failure: 'transport', delay: response.promise },
    ];
    fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/members');
    const grant = await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' });
    grant.focus();
    await user.keyboard('{Enter}');
    const elsewhere = screen.getByRole('button', { name: 'Send invitation' });
    if (moveAway) elsewhere.focus();
    routes.push({ path: `/members/${coach.id}`, status: 503, body: { detail: 'Unavailable. Try again.' } });
    response.resolve();
    const check = await screen.findByRole('button', { name: 'Check current member: Cole Coach' });
    expect(moveAway ? elsewhere : check).toHaveFocus();
    expect(grant).not.toBeInTheDocument();
  },
);

test('a delayed reinvitation does not steal focus after the user moves away', async () => {
  const response = deferred();
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([{ ...coach, status: 'revoked' }]) },
    {
      method: 'POST',
      path: `/members/${coach.id}/reinvite`,
      body: { ...coach, status: 'invited', version: 4 },
      delay: response.promise,
    },
  ]);
  const user = userEvent.setup();
  renderApp('/members');
  await user.click(await screen.findByRole('button', { name: 'Invite again Cole Coach' }));
  const elsewhere = screen.getByRole('button', { name: 'Send invitation' });
  elsewhere.focus();
  response.resolve();
  await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' });
  expect(elsewhere).toHaveFocus();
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
  expect(grant).toHaveFocus();
  await user.click(invite);
  expect(grant).toHaveTextContent('Saving…');
  expect(grant).toHaveAccessibleName('Saving… for Cole Coach');
  expect(invite).toHaveTextContent('Queueing…');
  expect(invite).toHaveAccessibleName('Queueing… Rory Member');
  const saving = screen.getByText('Saving administrator access for Cole Coach.');
  const queueing = screen.getByText('Queueing a new invitation for Rory Member.');
  expect(saving).toHaveAttribute('aria-live', 'polite');
  expect(queueing).toHaveAttribute('aria-live', 'polite');

  inviteResponse.resolve();
  expect(await screen.findByText('A new invitation email for Rory Member is queued.')).toBeVisible();
  expect(screen.queryByText('Queueing a new invitation for Rory Member.')).not.toBeInTheDocument();
  expect(saving).toHaveTextContent('Saving administrator access for Cole Coach.');
  expect(grant).toHaveAttribute('aria-busy', 'true');
  expect(revoke).toBeDisabled();
  await user.click(grant);
  await user.click(revoke);
  expect(screen.queryByRole('dialog', { name: 'Revoke access' })).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method !== 'GET')).toHaveLength(2);

  grantResponse.resolve();
  expect(await screen.findByText('Cole Coach now has administrator access.')).toBeVisible();
  expect(screen.queryByText('Saving administrator access for Cole Coach.')).not.toBeInTheDocument();
  const remove = screen.getByRole('button', { name: 'Remove administrator access for Cole Coach' });
  const removeResponse = deferred();
  routes.push({
    method: 'PATCH',
    path: `/members/${coach.id}`,
    body: { ...coach, version: 5 },
    delay: removeResponse.promise,
  });
  await user.click(remove);
  const dialog = screen.getByRole('dialog', { name: 'Remove administrator access' });
  const confirm = within(dialog).getByRole('button', { name: 'Remove administrator access' });
  await user.click(confirm);
  expect(confirm).toHaveTextContent('Saving…');
  expect(confirm).toHaveAttribute('aria-busy', 'true');
  removeResponse.resolve();
  expect(await screen.findByText('Cole Coach no longer has administrator access.')).toBeVisible();
  expect(calls.filter(({ method }) => method === 'PATCH').map(({ headers }) => headers['If-Match'])).toEqual([
    '"3"',
    '"4"',
  ]);
});

test.each(['success', 'error'] as const)('batched member completions announce both results (%s)', async (outcome) => {
  const response = deferred();
  const revoked = { ...coach, id: 'revoked-member', displayName: 'Rory Member', status: 'revoked' };
  const failure = 'The invitation could not be queued. Try again.';
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach, revoked]) },
    {
      method: 'PATCH',
      path: `/members/${coach.id}`,
      body: { ...coach, isAdministrator: true, version: 4 },
      delay: response.promise,
    },
    {
      method: 'POST',
      path: `/members/${revoked.id}/reinvite`,
      ...(outcome === 'success'
        ? { body: { ...revoked, status: 'invited', version: 4 } }
        : { status: 400, body: { title: failure } }),
      delay: response.promise,
    },
  ]);
  renderApp('/members');
  fireEvent.click(await screen.findByRole('button', { name: 'Grant administrator access for Cole Coach' }));
  fireEvent.click(screen.getByRole('button', { name: 'Invite again Rory Member' }));
  const status = screen.getByRole('status');
  const alert = screen.getByRole('alert');

  await act(async () => response.resolve());

  expect(within(status).getByText('Cole Coach now has administrator access.')).toBeVisible();
  if (outcome === 'success') {
    expect(within(status).getByText('A new invitation email for Rory Member is queued.')).toBeVisible();
  } else {
    expect(within(alert).getByText(failure)).toBeVisible();
  }
});

test.each([
  {
    before: coach,
    after: { ...coach, isAdministrator: true, version: 4 },
    button: 'Grant administrator access for Cole Coach',
    method: 'PATCH',
    suffix: '',
    message: 'Cole Coach now has administrator access.',
    cell: 'Yes',
  },
  {
    before: { ...coach, isAdministrator: true },
    after: { ...coach, version: 4 },
    button: 'Remove administrator access for Cole Coach',
    method: 'PATCH',
    suffix: '',
    message: 'Cole Coach no longer has administrator access.',
    cell: 'No',
    confirmation: 'Remove administrator access',
  },
  {
    before: coach,
    after: { ...coach, status: 'revoked', version: 4 },
    button: 'Revoke access for Cole Coach',
    method: 'POST',
    suffix: '/revoke',
    message: 'Cole Coach’s access is revoked.',
    cell: 'Access revoked',
    confirmation: 'Revoke access',
  },
  {
    before: { ...coach, status: 'revoked' },
    after: { ...coach, status: 'invited', invitedAt: '2026-01-02T10:00:00Z', version: 4 },
    button: 'Invite again Cole Coach',
    method: 'POST',
    suffix: '/reinvite',
    message: 'A new invitation email for Cole Coach is queued.',
    cell: 'Invited',
  },
])('checks authoritative state without replaying "$button" when its response is lost', async (operation) => {
  const response = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([], 'later') },
    { path: /\/members\?.*cursor=later$/, body: page([operation.before]) },
    {
      method: operation.method,
      path: `/members/${coach.id}${operation.suffix}`,
      failure: 'transport',
      delay: response.promise,
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  await act(async () => renderApp('/members'));
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  await user.click(await screen.findByRole('button', { name: operation.button }));
  if (operation.confirmation !== undefined) {
    const dialog = screen.getByRole('dialog', { name: operation.confirmation });
    await user.click(within(dialog).getByRole('button', { name: operation.confirmation }));
  }
  const start = calls.length;
  routes.push({ path: `/members/${coach.id}`, body: operation.after });
  response.resolve();
  expect(await screen.findByText(operation.message)).toBeVisible();
  expect(
    within(screen.getByRole('row', { name: /^Cole Coach / })).getByRole('cell', { name: operation.cell }),
  ).toBeVisible();
  expect(calls.filter(({ method }) => method !== 'GET')).toHaveLength(1);
  expect(calls.slice(start).map(({ path }) => path)).toEqual([`/members/${coach.id}`]);
});

test('a timed-out member check can be retried without replaying the mutation or claiming success', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const path = `/members/${coach.id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([coach]) },
    { method: 'PATCH', path, failure: 'body' },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/members'));
  const grant = screen.getByRole('button', { name: 'Grant administrator access for Cole Coach' });
  routes.push({ path, delay: deferred().promise });
  await act(async () => fireEvent.click(grant));
  expect(grant).toHaveAttribute('aria-busy', 'true');
  const stalled = vi.mocked(fetch).mock.lastCall;
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(stalled?.[1]?.signal?.aborted).toBe(true);
  expect(screen.getByRole('alert')).toHaveTextContent('could not be confirmed. Use Check current member');
  expect(grant).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Revoke access for Cole Coach' })).not.toBeInTheDocument();

  const check = screen.getByRole('button', { name: 'Check current member: Cole Coach' });
  const retry = deferred();
  routes.push({ path, body: { ...coach, version: 4 }, delay: retry.promise });
  await act(async () => fireEvent.click(check));
  expect(check).toHaveTextContent('Checking member…');
  expect(check).toHaveAccessibleName('Checking member…: Cole Coach');
  expect(screen.getByText('Checking current member: Cole Coach.')).toHaveAttribute('aria-live', 'polite');
  await act(async () => retry.resolve());
  expect(screen.queryByText('Checking current member: Cole Coach.')).not.toBeInTheDocument();
  expect(screen.getByRole('alert')).toHaveTextContent('does not confirm the change');
  expect(screen.queryByText('Cole Coach now has administrator access.')).not.toBeInTheDocument();
  expect(calls.filter(({ method }) => method === 'PATCH')).toHaveLength(1);

  routes.push({ method: 'PATCH', path, body: { ...coach, isAdministrator: true, version: 5 } });
  await act(async () =>
    fireEvent.click(screen.getByRole('button', { name: 'Grant administrator access for Cole Coach' })),
  );
  expect(screen.getByRole('status')).toHaveTextContent('Cole Coach now has administrator access.');
  expect(calls.filter(({ method }) => method === 'PATCH').map(({ headers }) => headers['If-Match'])).toEqual([
    '"3"',
    '"4"',
  ]);
});
