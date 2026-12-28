import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, assert, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { expectModalDenial, expectModalFailure, renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const rig = {
  id: '00000000-0000-0000-0000-0000000000s1',
  displayName: 'Garage rig',
  contactEmail: 'rig@example.net',
  status: 'active',
  registeredAt: '2026-01-01T10:00:00Z',
  revokedAt: null,
  lastSeenAt: null,
};

test('explains the Staff Manager role and what job discovery reveals to administrators', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
  ]);
  renderApp('/staff-managers');

  const intro = await screen.findByText(/^Staff Managers are/);
  expect(intro).toBeVisible();
  expect(intro).toHaveTextContent("Staff Managers are trusted contributors' programs");
  expect(intro).toHaveTextContent(
    'discover available jobs, claim them and supervise the containers that do the processing',
  );
  expect(intro).toHaveTextContent(
    'Discovery shows only the information needed to claim a job, not job inputs or other club data',
  );
});

test.each(['registered', 'unconfirmed', 'checking'])(
  'a registration (%s) cannot override a confirmed pagination denial',
  async (result) => {
    const next = deferred();
    const late = deferred();
    const id = '00000000-0000-4000-8000-000000000003';
    const random = vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
    const registered = { ...rig, id, displayName: 'Attic rig', contactEmail: 'attic@example.net' };
    const calls = fakeApi([
      { path: '/me', body: administrator },
      { path: '/staff-managers', body: page([rig], 'next') },
      { path: /\/staff-managers\?.*cursor=next$/, status: 403, delay: next.promise },
      {
        method: 'POST',
        path: '/staff-managers',
        ...(result === 'registered'
          ? { status: 201, body: { ...registered, secret: 'hm_one-time' } }
          : {
              failure: 'transport',
            }),
        ...(result === 'checking' ? {} : { delay: late.promise }),
      },
      { path: `/staff-managers/${id}`, body: registered, delay: late.promise },
    ]);
    const user = userEvent.setup();
    await act(async () => renderApp('/staff-managers'));
    await user.click(screen.getByRole('button', { name: 'Load more' }));
    expect(calls.at(-1)?.path).toMatch(/cursor=next$/);
    await user.type(screen.getByLabelText(/^Name/), registered.displayName);
    await user.type(screen.getByLabelText(/^Contact email/), registered.contactEmail);
    const submit = screen.getByRole('button', { name: 'Register Staff Manager' });
    await user.click(submit);
    await act(async () => next.resolve());
    const guidance = within(screen.getByRole('main')).getByRole('alert');
    expect(guidance).toHaveTextContent('Ask one of the club’s administrators');

    await act(async () => late.resolve());
    expect(submit).toHaveFocus();
    expect(submit).toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument();
    expect(
      screen.queryByText(/Attic rig|registration could not be confirmed|revoke recovered registration/i),
    ).toBeNull();
    expect(calls.filter((call) => call.path === `/staff-managers/${id}`)).toHaveLength(result === 'checking' ? 1 : 0);
    expect(calls.filter((call) => call.method === 'POST')).toHaveLength(1);
    random.mockRestore();
  },
);

test('a late confirmed revocation cannot override a denied registrations list', async () => {
  const next = deferred();
  const late = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig], 'next') },
    { path: /\/staff-managers\?.*cursor=next$/, status: 401, delay: next.promise },
    {
      method: 'POST',
      path: `/staff-managers/${rig.id}/revoke`,
      body: { ...rig, status: 'revoked' },
      delay: late.promise,
    },
  ]);
  const user = userEvent.setup();
  await act(async () => renderApp('/staff-managers'));
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(calls.at(-1)?.path).toMatch(/cursor=next$/);
  await user.click(screen.getByRole('button', { name: `Revoke ${rig.displayName}` }));
  const dialog = within(screen.getByRole('dialog', { hidden: true }));
  await user.click(dialog.getByRole('button', { name: 'Revoke Staff Manager', hidden: true }));
  await act(async () => next.resolve());
  expect(screen.getByRole('link', { name: 'Sign in again' })).toBeVisible();
  const heading = screen.getByRole('heading', { name: 'All registrations' });
  expect(heading).toHaveFocus();
  await act(async () => late.resolve());
  expect(heading).toHaveFocus();
  expect(screen.queryByText(/Garage rig|revocation could not be confirmed/i)).toBeNull();
  expect(calls.filter((call) => call.path.startsWith(`/staff-managers/${rig.id}`)).map((call) => call.method)).toEqual([
    'POST',
  ]);
});

test.each([
  ['success', 'Copied.'],
  ['failure', "Copying didn't work. Select the secret and copy it."],
])('registering shows the secret once and acknowledges a pending copy before %s', async (result, message) => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    {
      method: 'POST',
      path: '/staff-managers',
      status: 201,
      body: { ...rig, id: '00000000-0000-0000-0000-0000000000s2', displayName: 'Attic rig', secret: 'hm_secret-value' },
    },
  ]);
  // userEvent installs its own clipboard; replace it afterwards.
  const user = userEvent.setup();
  const clipboard = deferred();
  const writeText = vi.fn(async () => {
    await clipboard.promise;
    if (result === 'failure') throw new DOMException('Clipboard unavailable', 'NotAllowedError');
  });
  Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
  renderApp('/staff-managers');

  await user.type(await screen.findByLabelText(/^Name/), 'Attic rig');
  await user.type(screen.getByLabelText(/^Contact email/), 'attic@example.net');
  await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));

  const dialog = await screen.findByRole('dialog', { name: 'Secret for Attic rig', hidden: true });
  expect(dialog).toHaveTextContent('register the Staff Manager again');
  expect(within(dialog).getByDisplayValue('hm_secret-value')).toBeInTheDocument();
  expect(dialog).toHaveTextContent('It is shown only once');
  expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
    displayName: 'Attic rig',
    contactEmail: 'attic@example.net',
    registrationId: expect.stringMatching(/^[\da-f-]{36}$/),
  });

  const button = within(dialog).getByRole('button', { name: 'Copy secret', hidden: true });
  const status = within(dialog).getByRole('status', { hidden: true });
  const alert = within(dialog).getByRole('alert', { hidden: true });
  expect(alert).toBeEmptyDOMElement();
  await user.click(button);
  expect(button).toHaveAttribute('aria-busy', 'true');
  expect(button).toHaveAttribute('aria-disabled', 'true');
  expect(status).toHaveTextContent('Copying secret.');
  await user.click(button);
  await user.keyboard('{Enter}');
  expect(writeText).toHaveBeenCalledTimes(1);
  expect(writeText).toHaveBeenCalledWith('hm_secret-value');
  clipboard.resolve();
  expect(await within(dialog).findByText(message)).toBe(result === 'success' ? status : alert);
  expect(status).not.toHaveTextContent('hm_secret-value');
  expect(alert).not.toHaveTextContent('hm_secret-value');
  expect(button).toHaveAttribute('aria-busy', 'false');

  await user.click(within(dialog).getByRole('button', { name: 'I have stored the secret', hidden: true }));
  expect(screen.queryByDisplayValue('hm_secret-value')).not.toBeInTheDocument();
  expect(await screen.findByRole('cell', { name: 'Attic rig' })).toBeInTheDocument();
});

test.each(['success', 'failure'])('a stalled secret copy offers manual copying and ignores late %s', async (result) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const secret = 'hm_test-stalled-copy';
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    { method: 'POST', path: '/staff-managers', status: 201, body: { ...rig, secret } },
  ]);
  const clipboard = deferred();
  const writeText = vi.fn(async () => {
    await clipboard.promise;
    if (result === 'failure') throw new DOMException('Clipboard unavailable', 'NotAllowedError');
  });
  vi.stubGlobal('navigator', Object.defineProperty(Object.create(navigator), 'clipboard', { value: { writeText } }));

  await act(async () => renderApp('/staff-managers'));
  fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: rig.displayName } });
  fireEvent.change(screen.getByLabelText(/^Contact email/), { target: { value: rig.contactEmail } });
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Register Staff Manager' })));

  const dialog = within(screen.getByRole('dialog', { name: `Secret for ${rig.displayName}`, hidden: true }));
  const copy = dialog.getByRole('button', { name: 'Copy secret', hidden: true });
  const status = dialog.getByRole('status', { hidden: true });
  const alert = dialog.getByRole('alert', { hidden: true });
  expect(alert).toBeEmptyDOMElement();
  fireEvent.click(copy);
  expect(status).toHaveTextContent('Copying secret.');
  await act(async () => vi.advanceTimersByTimeAsync(5000));

  const guidance = 'Copying could not be confirmed. Select the secret and copy it manually.';
  expect(alert).toHaveTextContent(guidance);
  expect(alert).not.toHaveTextContent(secret);
  expect(status).toBeEmptyDOMElement();
  expect(copy).toHaveAttribute('aria-busy', 'false');
  expect(copy).toHaveAttribute('aria-disabled', 'true');
  expect(dialog.getByDisplayValue(secret)).toBeInTheDocument();
  fireEvent.click(copy);
  expect(writeText).toHaveBeenCalledExactlyOnceWith(secret);

  await act(async () => clipboard.resolve());
  expect(alert.textContent).toBe(guidance);
  expect(copy).toHaveAttribute('aria-disabled', 'false');
});

test.each(['committed', 'unavailable', 'late'])(
  'a lost creation response is checked by exact ID when the status is %s',
  async (result) => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const id = '00000000-0000-4000-8000-000000000089';
    const uuid = vi.spyOn(crypto, 'randomUUID').mockReturnValue(id);
    const path = `/staff-managers/${id}`;
    const manager = { ...rig, id };
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/staff-managers', body: page([rig]) },
      { method: 'POST', path: '/staff-managers', failure: 'body' },
      result === 'unavailable'
        ? { path, delay: deferred().promise }
        : result === 'late'
          ? { path, status: 404 }
          : { path, body: manager },
    ];
    const calls = fakeApi(routes);
    await act(async () => renderApp('/staff-managers'));
    fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: manager.displayName } });
    fireEvent.change(screen.getByLabelText(/^Contact email/), { target: { value: manager.contactEmail } });
    const register = screen.getByRole('button', { name: 'Register Staff Manager' });
    try {
      await act(async () => fireEvent.click(register));
    } finally {
      uuid.mockRestore();
    }
    if (result === 'unavailable') {
      const signal = vi.mocked(fetch).mock.lastCall?.[1]?.signal;
      expect(screen.getByRole('button', { name: 'Checking registration…' })).toHaveAttribute('aria-busy', 'true');
      await act(async () => vi.advanceTimersByTimeAsync(5000));
      expect(signal?.aborted).toBe(true);
      expect(screen.getByRole('alert')).toHaveTextContent('Registration could not be confirmed.');
      expect(register).toHaveAttribute('aria-disabled', 'true');
      await act(async () => fireEvent.click(register));
      routes.push({ path, body: manager });
      await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Check new registration' })));
    } else if (result === 'late') {
      expect(screen.getByRole('alert')).toHaveTextContent('The submission was not found yet');
      expect(screen.getByLabelText(/^Name/)).toHaveValue(manager.displayName);
      expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
      routes.push({ method: 'POST', path: '/staff-managers', status: 409 }, { path, body: manager });
      const retry = screen.getByRole('button', { name: 'Retry registration' });
      retry.focus();
      await act(async () => fireEvent.click(retry));
      expect(register).toHaveFocus();
    }
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Use Revoke recovered registration, then register a replacement.',
    );
    expect(screen.getAllByRole('button', { name: 'Revoke Garage rig' })).toHaveLength(2);
    expect(screen.queryByRole('dialog', { name: /^Secret for/ })).not.toBeInTheDocument();
    expect(calls.filter((c) => c.path === path)).toHaveLength(result === 'committed' ? 1 : 2);
    const submission = { displayName: manager.displayName, contactEmail: manager.contactEmail, registrationId: id };
    expect(calls.filter((c) => c.method === 'POST').map(({ body }) => body)).toEqual(
      result === 'late' ? [submission, submission] : [submission],
    );
    routes.push({ method: 'POST', path: `${path}/revoke`, body: { ...manager, status: 'revoked' } });
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Revoke recovered registration' })));
    const dialog = within(screen.getByRole('dialog', { name: 'Revoke Staff Manager' }));
    await act(async () => fireEvent.click(dialog.getByRole('button', { name: 'Revoke Staff Manager' })));
    expect(calls.at(-1)).toMatchObject({ method: 'POST', path: `${path}/revoke` });
  },
);

test('a rejected registration announces and associates the field correction', async () => {
  const nameCorrection = 'Enter a name for this registration.';
  const emailCorrection = 'Enter a valid email address.';
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    {
      method: 'POST',
      path: '/staff-managers',
      status: 400,
      body: {
        title: 'Validation failed',
        status: 400,
        errors: { displayName: [nameCorrection], contactEmail: [emailCorrection] },
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  const name = await screen.findByLabelText(/^Name/);
  await user.type(name, 'Rig{Enter}');
  const alert = screen.getByRole('alert');
  await vi.waitFor(() => expect(alert).toHaveTextContent(emailCorrection));
  const email = screen.getByLabelText(/^Contact email/);
  expect(email).toHaveAttribute('aria-invalid', 'true');
  expect(email).toHaveAccessibleDescription(expect.stringContaining(emailCorrection));
  expect(name).toHaveAccessibleDescription(expect.stringContaining(nameCorrection));
  expect(alert).toHaveTextContent(nameCorrection);

  await user.type(email, 'rig@example.org');
  expect(email).toHaveFocus();
  expect(email).toHaveAttribute('aria-invalid', 'false');
  expect(email).toHaveAccessibleDescription('Receives an email if the registration is revoked.');
  expect(alert).not.toHaveTextContent(emailCorrection);
  expect(alert).toHaveTextContent(nameCorrection);
  expect(name).toHaveAccessibleDescription(expect.stringContaining(nameCorrection));

  await user.type(name, ' 2');
  expect(name).toHaveFocus();
  expect(name).toHaveAttribute('aria-invalid', 'false');
  expect(name).toHaveAccessibleDescription("For example the contributor's name and computer.");
  expect(alert).toBeEmptyDOMElement();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test('a new Staff Manager is reconciled without losing the cursor to later registrations', async () => {
  const registered = { ...rig, id: 'new', displayName: 'Attic rig' };
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig], 'next') },
    { method: 'POST', path: '/staff-managers', status: 201, body: { ...registered, secret: 'hm_secret-value' } },
    { path: /\/staff-managers\?.*cursor=next$/, body: page([registered], 'last') },
    { path: /\/staff-managers\?.*cursor=last$/, body: page([{ ...rig, id: 'last', displayName: 'Last rig' }]) },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.type(await screen.findByLabelText(/^Name/), registered.displayName);
  await user.type(screen.getByLabelText(/^Contact email/), registered.contactEmail);
  await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));
  const dialog = await screen.findByRole('dialog', { name: 'Secret for Attic rig' });
  await user.click(within(dialog).getByRole('button', { name: 'I have stored the secret', hidden: true }));
  const more = screen.getByRole('button', { name: 'Load more' });
  await user.click(more);
  expect(await screen.findByText('0 more items loaded. 2 shown.')).toBeInTheDocument();
  expect(screen.getByRole('row', { name: /^Attic rig / })).toBeInTheDocument();
  expect(more).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('row', { name: /^Last rig / })).toHaveFocus();
});

test('revoking needs confirmation that names the action, manager, and consequences', async () => {
  const revoked = { ...rig, status: 'revoked', revokedAt: '2026-01-02T10:00:00Z', settlementStatus: 'pending' };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    {
      method: 'POST',
      path: `/staff-managers/${rig.id}/revoke`,
      body: revoked,
    },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Revoke Garage rig' }));
  const dialog = await screen.findByRole('dialog', { name: 'Revoke Staff Manager', hidden: true });
  expect(dialog).toHaveTextContent('Revoke Garage rig?');
  expect(dialog).toHaveTextContent('Its secret and job credentials stop working at once.');
  expect(dialog).toHaveTextContent('a revocation email will be queued for rig@example.net');
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  const confirm = within(dialog).getByRole('button', { name: 'Revoke Staff Manager', hidden: true });
  expect(confirm).toBeVisible();
  expect(confirm).toHaveTextContent(/^Revoke Staff Manager$/);
  await user.click(confirm);

  expect(await screen.findByRole('status')).toHaveTextContent(
    'Garage rig lost access immediately. Open job attempts will be closed in the background. The revocation email is queued.',
  );
  expect(screen.getByRole('cell', { name: 'Revoked' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Revoke Garage rig' })).not.toBeInTheDocument();
  expect(screen.getByText('Closing open attempts.')).toBeInTheDocument();
  const path = `/staff-managers/${rig.id}`;
  routes.push({ path, body: { ...revoked, settlementStatus: 'retrying' } });
  expect(await screen.findByText(/The Platform will retry automatically/, {}, { timeout: 3000 })).toHaveAttribute(
    'aria-live',
    'assertive',
  );
  routes.push({ path, body: { ...revoked, settlementStatus: 'completed' } });
  expect(await screen.findByText('All open attempts closed.', {}, { timeout: 3000 })).toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent('The revocation email is queued.');
});

test('a stalled settlement check is cancelled before polling continues to completion', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const revoked = { ...rig, status: 'revoked', revokedAt: '2026-01-02T10:00:00Z', settlementStatus: 'pending' };
  const path = `/staff-managers/${rig.id}`;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([revoked]) },
    { path, body: { ...revoked, settlementStatus: 'completed' } },
  ]);
  const respond = globalThis.fetch;
  const aborted = vi.fn();
  let polls = 0;
  vi.stubGlobal('fetch', (input: string, init: RequestInit) => {
    if (input.endsWith(path) && ++polls === 1) {
      return new Promise<Response>((_, reject) => {
        init.signal?.addEventListener(
          'abort',
          () => {
            aborted();
            reject(init.signal?.reason);
          },
          { once: true },
        );
      });
    }
    return respond(input, init);
  });
  await act(async () => {
    renderApp('/staff-managers');
  });

  await act(async () => vi.advanceTimersByTimeAsync(5999));
  expect(polls).toBe(1);
  expect(aborted).not.toHaveBeenCalled();
  await act(async () => vi.advanceTimersByTimeAsync(1));
  expect(aborted).toHaveBeenCalledTimes(1);
  expect(screen.getByText(/timed out.*Checking again automatically/)).toHaveAttribute('aria-live', 'assertive');
  expect(polls).toBe(1);

  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(screen.getByText('All open attempts closed.')).toHaveAttribute('aria-live', 'polite');
  expect(screen.queryByText(/timed out/)).not.toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(10000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(1);
});

test.each([401, 403])('settlement recovers from an outage but stops checking after HTTP %i', async (status) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const revoked = { ...rig, status: 'revoked', settlementStatus: 'pending' };
  const path = `/staff-managers/${rig.id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([revoked]) },
    { path, status: 503 },
    { path: `${path}/attempts`, body: page([]) },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/staff-managers'));
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1000));
  const pending = screen.getByText('Closing open attempts.');
  expect(pending).toHaveAttribute('aria-live', 'polite');
  const alerts = Array.from(pending.closest('td')?.querySelectorAll('[aria-live="assertive"]') ?? []);
  expect(alerts).toHaveLength(2);
  await tick();
  const alert = screen.getByText(/Could not refresh settlement status/);
  expect(alerts).toContain(alert);
  expect(alert).toHaveTextContent('Checking again automatically.');
  const announce = vi.fn();
  const observer = new MutationObserver(announce);
  observer.observe(alert, { childList: true, characterData: true, subtree: true });
  await tick();
  observer.disconnect();
  expect(announce).not.toHaveBeenCalled();
  routes.push({ path, body: revoked });
  await tick();
  expect(screen.getByText('Closing open attempts.')).toBeInTheDocument();
  expect(screen.queryByText(/Could not refresh settlement status/)).not.toBeInTheDocument();
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Show jobs of Garage rig' })));
  const dialog = screen.getByRole('dialog', { name: 'Jobs of Garage rig' });
  const focused = document.activeElement;
  routes.push({ path, status });
  await tick();
  const feedback = expectModalDenial(dialog, /view attempt settlement status/);
  expect(feedback.getByText(/view attempt settlement status/)).not.toHaveTextContent(rig.displayName);
  if (status === 401) expect(feedback.getByRole('link', { name: 'Sign in again' })).toHaveAttribute('href', '/sign-in');
  expect(document.activeElement).toBe(focused);
  expect(screen.getByText(/view attempt settlement status/, { selector: '[role="alert"]' })).toHaveTextContent(
    status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators',
  );
  expect(screen.queryByText(/Closing open attempts|checking again automatically/i)).not.toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(15_000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(4);
});

test('entry into settlement retrying alerts once without interrupting polling', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const revoked = { ...rig, status: 'revoked', settlementStatus: 'pending' };
  const path = `/staff-managers/${rig.id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([revoked]) },
    { path, body: { ...revoked, settlementStatus: 'retrying' } },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/staff-managers'));
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1000));
  const cell = screen.getByRole('cell', { name: 'Closing open attempts.' });
  const alerts = Array.from(cell.querySelectorAll('[aria-live="assertive"]'));
  await tick();
  const alert = within(cell).getByText(/Closing attempts failed/);
  expect(alerts).toContain(alert);
  const announce = vi.fn();
  const observer = new MutationObserver(announce);
  observer.observe(alert, { childList: true, characterData: true, subtree: true });
  await tick();
  observer.disconnect();
  expect(announce).not.toHaveBeenCalled();
  routes.push({ path, body: { ...revoked, settlementStatus: 'completed' } });
  await tick();
  expect(alert).toBeEmptyDOMElement();
  expect(within(cell).getByText('All open attempts closed.')).toHaveAttribute('aria-live', 'polite');
  expect(calls.filter((call) => call.path === path)).toHaveLength(3);
});

test.each(['retrying', 'status check'])('a retained settlement %s failure stays quiet in job history', async (kind) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const revoked = { ...rig, status: 'revoked', settlementStatus: 'pending' };
  const path = `/staff-managers/${rig.id}`;
  const healthy = { path, body: revoked };
  const failure =
    kind === 'retrying' ? { path, body: { ...revoked, settlementStatus: 'retrying' } } : { path, status: 503 };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([revoked]) },
    { path: `${path}/attempts`, body: page([]) },
    failure,
  ];
  fakeApi(routes);
  await act(async () => renderApp('/staff-managers'));
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1000));
  const message =
    kind === 'retrying' ? /Garage rig: Closing attempts failed/ : /Garage rig: Could not refresh settlement status/;
  await tick();
  const open = async () => {
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Show jobs of Garage rig' })));
    return screen.getByRole('dialog', { name: 'Jobs of Garage rig' });
  };
  const dialog = await open();
  const close = within(dialog).getByRole('button', { name: 'Close' });
  expectModalFailure(dialog, message, false);
  await tick();
  expectModalFailure(dialog, message, false);
  routes.push(healthy);
  await tick();
  expect(within(dialog).queryByText(message)).not.toBeInTheDocument();
  expect(within(dialog).getByText('Garage rig: Closing open attempts.').closest('[aria-live="polite"]')).not.toBeNull();
  routes.push(failure);
  await tick();
  const fresh = expectModalFailure(dialog, message, true);
  await tick();
  expect(expectModalFailure(dialog, message, true)).toBe(fresh);
  expect(close).toHaveFocus();
  fireEvent.click(close);
  expectModalFailure(await open(), message, false);
});

test.each([401, 403])('settlement stops polling when the HTTP %i body stalls', async (status) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const revoked = { ...rig, status: 'revoked', settlementStatus: 'pending' };
  const path = `/staff-managers/${rig.id}`;
  const body = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([revoked]) },
    { path, status, body: { title: 'Denied' }, bodyDelay: body.promise },
  ]);
  await act(async () => renderApp('/staff-managers'));
  await act(async () => vi.advanceTimersByTimeAsync(6000));

  expect(screen.getByText(/view attempt settlement status/, { selector: '[role="alert"]' })).toHaveTextContent(
    status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators',
  );
  expect(screen.queryByText(/Closing open attempts|checking again automatically/i)).not.toBeInTheDocument();
  body.resolve();
  await act(async () => vi.advanceTimersByTimeAsync(15_000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(1);
});

test('a lost revocation response on a later page checks that registration without reloading or replaying', async () => {
  const later = { ...rig, id: 'later', displayName: 'Later rig' };
  const revoked = { ...later, status: 'revoked', settlementStatus: 'pending' };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig], 'later') },
    { path: /cursor=later$/, body: page([later]) },
    { method: 'POST', path: '/staff-managers/later/revoke', failure: 'transport' },
    { path: '/staff-managers/later', body: revoked },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  await act(async () => renderApp('/staff-managers'));
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  await user.click(await screen.findByRole('button', { name: 'Revoke Later rig' }));
  const dialog = screen.getByRole('dialog', { name: 'Revoke Staff Manager' });
  await user.click(within(dialog).getByRole('button', { name: 'Revoke Staff Manager' }));
  expect(await screen.findByRole('status')).toHaveTextContent('Later rig lost access immediately.');
  expect(screen.getByRole('cell', { name: 'Garage rig' })).toBeVisible();
  expect(within(screen.getByRole('row', { name: /^Later rig / })).getByRole('cell', { name: 'Revoked' })).toBeVisible();
  expect(screen.getByText('Closing open attempts.')).toBeVisible();
  expect(calls.filter(({ path }) => path === '/staff-managers?limit=50')).toHaveLength(1);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
  routes.push({ path: '/staff-managers/later', body: { ...revoked, settlementStatus: 'completed' } });
  expect(await screen.findByText('All open attempts closed.', {}, { timeout: 3000 })).toBeVisible();
});

test('a stalled revocation status check is bounded and retryable without repeating the mutation', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    { method: 'POST', path: `/staff-managers/${rig.id}/revoke`, failure: 'body' },
    { path: `/staff-managers/${rig.id}`, delay: deferred().promise },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/staff-managers'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Revoke Garage rig' })));
  await act(async () =>
    fireEvent.click(
      within(screen.getByRole('dialog', { name: 'Revoke Staff Manager' })).getByRole('button', {
        name: 'Revoke Staff Manager',
      }),
    ),
  );
  const signal = vi.mocked(fetch).mock.lastCall?.[1]?.signal;
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(signal?.aborted).toBe(true);
  expect(screen.getByRole('alert')).toHaveTextContent('could not be confirmed. Use Check registration');
  expect(screen.queryByRole('button', { name: 'Revoke Garage rig' })).not.toBeInTheDocument();
  expect(screen.queryByText('Garage rig lost access immediately.')).not.toBeInTheDocument();
  routes.push({ path: `/staff-managers/${rig.id}`, status: 503, body: { detail: 'Unavailable. Try again.' } });
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Check registration: Garage rig' })));
  expect(screen.getByRole('alert')).toHaveTextContent('could not be confirmed');
  const response = deferred();
  routes.push({
    path: `/staff-managers/${rig.id}`,
    body: { ...rig, status: 'revoked', settlementStatus: 'completed' },
    delay: response.promise,
  });
  const check = screen.getByRole('button', { name: 'Check registration: Garage rig' });
  await act(async () => fireEvent.click(check));
  expect(check).toHaveTextContent('Checking registration…');
  expect(check).toHaveAccessibleName('Checking registration…: Garage rig');
  expect(screen.getByText('Checking registration: Garage rig.')).toHaveAttribute('aria-live', 'polite');
  await act(async () => response.resolve());
  expect(screen.queryByText('Checking registration: Garage rig.')).not.toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent('Garage rig lost access immediately.');
  expect(screen.getByText('All open attempts closed.')).toBeVisible();
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
  expect(calls.filter(({ path }) => path === '/staff-managers?limit=50')).toHaveLength(1);
});

test('a registration lists the jobs it claimed', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    {
      path: `/staff-managers/${rig.id}/attempts`,
      body: page([
        {
          id: 'a1',
          jobId: 'j1',
          jobKind: 'detection',
          attemptNumber: 2,
          claimedAt: '2026-01-01T11:00:00Z',
          progressPercent: 40,
          endedAt: '2026-01-01T11:10:00Z',
          result: 'expired',
          failureReason: 'no progress for 5 minutes',
        },
      ]),
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Show jobs of Garage rig' }));
  const dialog = await screen.findByRole('dialog', { name: 'Jobs of Garage rig', hidden: true });
  expect(await within(dialog).findByRole('cell', { name: 'Detection, attempt 2', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'Expired', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'no progress for 5 minutes', hidden: true })).toBeInTheDocument();
});

test('job history announces a polling failure in the open dialog and recovers automatically', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const path = `/staff-managers/${rig.id}/attempts`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    { path, body: page([]) },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/staff-managers'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Show jobs of Garage rig' })));
  const dialog = screen.getByRole('dialog', { name: 'Jobs of Garage rig' });
  const alert = dialog.querySelector('[aria-live="assertive"]');
  assert(alert);
  expect(alert).toBeEmptyDOMElement();
  routes.push({ path, status: 503 });
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1500));
  await tick();
  expect(alert).toHaveTextContent('Could not refresh this list. It will be checked again automatically.');
  const announce = vi.fn();
  const observer = new MutationObserver(announce);
  observer.observe(alert, { childList: true, characterData: true, subtree: true });
  await tick();
  observer.disconnect();
  expect(announce).not.toHaveBeenCalled();
  routes.push({ path, body: page([]) });
  await tick();
  expect(alert).toBeEmptyDOMElement();
  expect(calls.filter((call) => call.path.startsWith(path))).toHaveLength(4);
});

test('a denied revocation check stops recovery and does not report the Staff Manager revoked', async () => {
  const path = `/staff-managers/${rig.id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    { method: 'POST', path: `${path}/revoke`, failure: 'body' },
    { path, status: 503 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Revoke Garage rig' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Revoke Staff Manager' }));
  await user.click(dialog.getByRole('button', { name: 'Revoke Staff Manager' }));
  const check = await screen.findByRole('button', { name: 'Check registration: Garage rig' });
  const arrives = deferred();
  routes.push({ path, status: 401, delay: arrives.promise }, { path: `${path}/attempts`, body: page([]) });
  await user.click(check);
  await user.click(screen.getByRole('button', { name: 'Show jobs of Garage rig' }));
  const history = screen.getByRole('dialog', { name: 'Jobs of Garage rig' });
  const focused = document.activeElement;
  await act(async () => arrives.resolve());
  const feedback = expectModalDenial(history, /Revocation could not be confirmed/);
  expect(feedback.getByText(/Revocation could not be confirmed/)).not.toHaveTextContent(rig.displayName);
  expect(feedback.getByRole('link', { name: 'Sign in again' })).toHaveAttribute('href', '/sign-in');
  expect(document.activeElement).toBe(focused);

  const row = within(screen.getByRole('row', { name: /^Garage rig / }));
  const notice = await row.findByRole('alert');
  expect(notice).toHaveTextContent('Revocation could not be confirmed');
  expect(notice).not.toHaveTextContent(rig.displayName);
  expect(notice).toHaveTextContent('Sign in again');
  expect(row.queryByRole('button', { name: /check registration|revoke/i })).toBeNull();
  expect(screen.queryByText(/Use Check registration to try again/)).toBeNull();
  expect(row.getByRole('cell', { name: 'Active' })).toBeVisible();
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
  expect(
    calls.filter((call) => call.path === path || call.path === `${path}/revoke`).map((call) => call.method),
  ).toEqual(['POST', 'GET', 'GET']);
});

test.each([
  { status: 401, denial: true, detail: 'Sign in again' },
  { status: 403, denial: true, detail: 'Ask one of the club’s administrators' },
  { status: 403, denial: false, detail: 'The request could not be verified. Reload the page and try again.' },
])(
  'revocation distinguishes authorization denial from request verification: $detail',
  async ({ status, denial, detail }) => {
    const response = deferred();
    const path = `/staff-managers/${rig.id}`;
    const calls = fakeApi([
      { path: '/me', body: administrator },
      { path: '/staff-managers', body: page([rig]) },
      {
        method: 'POST',
        path: `${path}/revoke`,
        status,
        body: { title: 'Rejected', ...(denial ? {} : { detail }) },
        delay: response.promise,
      },
    ]);
    const user = userEvent.setup();
    renderApp('/staff-managers');
    const opener = await screen.findByRole('button', { name: 'Revoke Garage rig' });
    await user.click(opener);
    const dialog = within(screen.getByRole('dialog', { name: 'Revoke Staff Manager' }));
    await user.click(dialog.getByRole('button', { name: 'Revoke Staff Manager' }));
    await act(async () => response.resolve());

    const row = within(screen.getByRole('row', { name: /^Garage rig / }));
    if (denial) {
      const notice = await row.findByRole('alert');
      expect(notice).toHaveTextContent('Revocation was denied.');
      expect(notice).toHaveTextContent(detail);
      expect(opener).not.toBeInTheDocument();
      expect(screen.getByRole('heading', { name: 'All registrations' })).toHaveFocus();
    } else {
      expect(await screen.findByText(detail)).toBeVisible();
      expect(opener).toHaveFocus();
    }
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(row.queryByRole('button', { name: /check registration/i })).toBeNull();
    expect(row.getByRole('cell', { name: 'Active' })).toBeVisible();
    expect(screen.getByRole('status')).toBeEmptyDOMElement();
    expect(calls.filter((call) => call.path.startsWith(path)).map((call) => call.method)).toEqual(['POST']);
  },
);

test('open job attempts refresh through progress, a temporary error and a final result', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const path = `/staff-managers/${rig.id}/attempts`;
  const attempt = {
    id: 'a1',
    jobId: 'j1',
    jobKind: 'detection',
    attemptNumber: 1,
    claimedAt: '2026-01-01T11:00:00Z',
    progressPercent: 10,
  };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    { path, body: page([attempt]) },
  ];
  const calls = fakeApi(routes);
  await act(async () => {
    renderApp('/staff-managers');
  });
  const showJobs = screen.getByRole('button', { name: 'Show jobs of Garage rig' });
  showJobs.focus();
  await act(async () => {
    fireEvent.click(showJobs);
  });
  const dialog = within(screen.getByRole('dialog', { name: 'Jobs of Garage rig', hidden: true }));
  const close = dialog.getByRole('button', { name: 'Close', hidden: true });
  expect(dialog.getByText('10 %')).toBeInTheDocument();

  routes.push({ path, body: page([{ ...attempt, progressPercent: 65 }]) });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(dialog.getByText('65 %')).toBeInTheDocument();
  const stalled = deferred();
  routes.push({ path, delay: stalled.promise, body: page([attempt]) });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  const signal = vi.mocked(fetch).mock.calls.at(-1)?.[1]?.signal;
  expect(signal?.aborted).toBe(false);
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(signal?.aborted).toBe(true);
  const alert = dialog.getByText(/Could not refresh this list/);
  expect(alert.closest('[aria-live="assertive"]')).not.toBeNull();
  expect(dialog.getByRole('heading', { name: 'Jobs of Garage rig', hidden: true })).toBeInTheDocument();
  expect(dialog.getByText('65 %')).toBeInTheDocument();

  routes.push({
    path,
    body: page([{ ...attempt, progressPercent: 65, result: 'failed', failureReason: 'Worker stopped.' }]),
  });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  await act(async () => stalled.resolve());
  expect(dialog.getByText('Failed')).toBeInTheDocument();
  expect(dialog.getByText('Worker stopped.')).toBeInTheDocument();
  expect(dialog.queryByText(/Could not refresh this list/)).not.toBeInTheDocument();
  expect(close).toHaveFocus();
  fireEvent.click(close);
  const before = calls.length;
  await act(async () => vi.advanceTimersByTimeAsync(3000));
  expect(calls).toHaveLength(before);
  await act(async () => fireEvent.click(showJobs));
  const reopened = within(screen.getByRole('dialog', { name: 'Jobs of Garage rig' }));
  expect(reopened.queryByText(/Could not refresh this list/)).not.toBeInTheDocument();
  routes.push({ path, status: 503 });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(reopened.getByText(/Could not refresh this list/).closest('[aria-live="assertive"]')).not.toBeNull();
});

test.each([401, 403])(
  'open job history clears its registration name and rows and stops polling after HTTP %i',
  async (status) => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const path = `/staff-managers/${rig.id}/attempts`;
    const attempt = {
      id: 'a1',
      jobId: 'j1',
      jobKind: 'detection',
      attemptNumber: 1,
      claimedAt: '2026-01-01T11:00:00Z',
      progressPercent: 10,
    };
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/staff-managers', body: page([rig]) },
      { path, body: page([attempt]) },
    ];
    const calls = fakeApi(routes);
    await act(async () => {
      renderApp('/staff-managers');
    });
    const showJobs = screen.getByRole('button', { name: 'Show jobs of Garage rig' });
    await act(async () => fireEvent.click(showJobs));
    const dialog = screen.getByRole('dialog', { name: 'Jobs of Garage rig', hidden: true });
    const history = within(dialog);
    expect(history.getByText('10 %')).toBeInTheDocument();

    routes.push({ path, status, body: { title: 'Denied' } });
    await act(async () => vi.advanceTimersByTimeAsync(1500));
    expect(dialog).toHaveAccessibleName('Job history');
    expect(history.getByRole('region', { hidden: true })).toHaveAccessibleName('Job history');
    expect(dialog).not.toHaveTextContent(rig.displayName);
    expect(history.getByRole('alert', { hidden: true })).toHaveTextContent(
      status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators if you need access.',
    );
    expect(history.queryByText('10 %')).not.toBeInTheDocument();
    expect(history.queryByRole('table', { hidden: true })).not.toBeInTheDocument();
    expect(history.queryByText(/checked again automatically/)).not.toBeInTheDocument();
    expect(history.getByRole('button', { name: 'Close', hidden: true })).toHaveFocus();

    const before = calls.length;
    await act(async () => vi.advanceTimersByTimeAsync(6000));
    expect(calls).toHaveLength(before);
  },
);
