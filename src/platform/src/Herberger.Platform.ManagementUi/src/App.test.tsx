import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from './test/fakeApi';
import { renderApp } from './test/renderApp';

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

test('a signed-out visitor is sent to sign-in', async () => {
  fakeApi([{ path: '/me', status: 401, body: { title: 'Sign in', status: 401 } }]);
  renderApp('/members');
  expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
});

test('the skip link is the first focusable element and the menu offers administration only', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
  ]);
  renderApp('/members');
  await screen.findByRole('heading', { level: 1, name: 'Members' });
  const focusable = document.querySelectorAll('a[href], button');
  expect(focusable[0]).toHaveTextContent('Skip to main content');
  const nav = screen.getByRole('navigation', { name: 'Administration' });
  const labels = [...nav.querySelectorAll('a')].map((a) => a.textContent);
  expect(labels).toEqual([
    'Members',
    'Teams',
    'Media',
    'Processing',
    'Staff Managers',
    'Email deliveries',
    'Access denials',
    'Settings',
  ]);
  expect(nav.textContent).not.toMatch(/match|video|analysis|presentation/i);
  await waitFor(() => expect(document.title).toBe('Members – Herberger club administration'));
});

test('a coach who signs in sees no permission and the administrator to ask', async () => {
  fakeApi([
    {
      path: '/me',
      status: 403,
      body: { title: 'No permission', status: 403, detail: 'Ask Ada Admin.', contact: 'Ada Admin' },
    },
  ]);
  renderApp('/teams');
  expect(await screen.findByRole('heading', { level: 1, name: 'No permission' })).toBeInTheDocument();
  expect(screen.getByText(/Ask Ada Admin, one of the club’s administrators/)).toBeInTheDocument();
});

test('an unknown address only recommends the administration menu once it is available', async () => {
  const session = deferred();
  fakeApi([
    { path: '/me', body: administrator, delay: session.promise },
    { path: '/members', body: page([]) },
  ]);
  const user = userEvent.setup();
  renderApp('/matches');
  const heading = screen.getByRole('heading', { level: 1, name: 'Page not found' });
  expect(screen.getByText('There is no page at this address.')).toBeInTheDocument();
  expect(screen.getByText('Checking session…')).toBeInTheDocument();
  expect(screen.queryByText(/Use the menu/)).not.toBeInTheDocument();
  expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
  expect(document.title).toBe('Page not found – Herberger club administration');
  await user.tab();
  expect(screen.getByRole('link', { name: 'Skip to main content' })).toHaveFocus();
  session.resolve();
  const menu = await screen.findByRole('navigation', { name: 'Administration' });
  expect(screen.getByText(/Use the menu/)).toBeInTheDocument();
  expect(heading).toBeInTheDocument();
  await user.tab();
  expect(within(menu).getByRole('link', { name: 'Members' })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('heading', { name: 'Members', level: 1 })).toHaveFocus();
});

test('a signed-out visitor at an unknown address can reach sign-in by keyboard', async () => {
  fakeApi([{ path: '/me', status: 401 }]);
  const user = userEvent.setup();
  renderApp('/matches');
  const signIn = await screen.findByRole('link', { name: 'Sign in' });
  expect(screen.queryByText(/Use the menu/)).not.toBeInTheDocument();
  await user.tab();
  expect(screen.getByRole('link', { name: 'Skip to main content' })).toHaveFocus();
  await user.tab();
  expect(signIn).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toHaveFocus();
});

test.each(['Ada Admin', undefined])('a member at an unknown address is told whom to ask (%s)', async (contact) => {
  fakeApi([{ path: '/me', status: 403, body: { title: 'No permission', contact } }]);
  renderApp('/matches');
  expect(
    await screen.findByText(
      contact === undefined
        ? 'Ask one of the club’s administrators if you need access.'
        : `Ask ${contact}, one of the club’s administrators, if you need access.`,
    ),
  ).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Page not found', level: 1 })).toBeInTheDocument();
  expect(screen.queryByText(/Use the menu/)).not.toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Sign in' })).not.toBeInTheDocument();
});

for (const duringSignOut of [false, true]) {
  test.each([
    { status: 200, body: administrator, guidance: /Use the menu/ },
    { status: 401, body: undefined, guidance: /Sign in to use club administration/ },
    { status: 403, body: { title: 'No permission', status: 403, contact: 'Ada Admin' }, guidance: /Ask Ada Admin/ },
    { status: 503, body: undefined, guidance: /Check your connection/ },
  ])(
    `an unknown address announces retry result $status ${duringSignOut ? 'after unconfirmed sign-out' : 'on entry'}`,
    async ({ status, body, guidance }) => {
      const unavailable = { path: '/me', status: 503 };
      const routes: FakeRoute[] = [duringSignOut ? { path: '/me', body: administrator } : unavailable];
      const calls = fakeApi(routes);
      const user = userEvent.setup();
      renderApp('/matches');
      const main = within(screen.getByRole('main'));
      const heading = main.getByRole('heading', { name: 'Page not found', level: 1 });
      if (duringSignOut) {
        const signOut = await screen.findByRole('button', { name: 'Sign out' });
        routes.push({ path: '/auth/sign-out', method: 'POST', failure: 'transport' }, unavailable);
        await user.click(signOut);
        expect(heading).toHaveFocus();
      }

      const retry = await main.findByRole('button', { name: 'Try again' });
      const alert = main.getByRole('alert');
      const result = main.getByRole('status');
      expect(alert).toHaveTextContent(
        duringSignOut ? 'Sign-out could not be confirmed.' : 'We couldn’t check your session.',
      );
      expect(result).toBeEmptyDOMElement();
      if (!duringSignOut) {
        await user.tab();
        expect(screen.getByRole('link', { name: 'Skip to main content' })).toHaveFocus();
      }
      await user.tab();
      expect(retry).toHaveFocus();
      const pending = deferred();
      routes.push({ path: '/me', status, body, delay: pending.promise });
      await user.keyboard('{Enter}');
      expect(main.getByRole('button', { name: 'Checking session…' })).toBe(retry);
      expect(retry).toHaveAttribute('aria-busy', 'true');
      expect(alert).toBeEmptyDOMElement();
      await user.keyboard('{Enter}');
      await act(async () => pending.resolve());

      if (duringSignOut && status === 401) {
        expect(await screen.findByText('You are signed out.')).toBeVisible();
        expect(await main.findByRole('heading', { name: 'Sign in', level: 1 })).toHaveFocus();
      } else {
        expect(document.title).toBe('Page not found – Herberger club administration');
        if (status === 503) {
          expect(main.getByRole('alert')).toBe(alert);
          expect(alert).toHaveTextContent(guidance);
          expect(main.getByRole('button', { name: 'Try again' })).toHaveFocus();
        } else {
          expect(main.getByRole('status')).toBe(result);
          expect(result).toHaveTextContent(guidance);
          expect(heading).toHaveFocus();
          if (status === 401) {
            await user.tab();
            expect(main.getByRole('link', { name: 'Sign in' })).toHaveFocus();
          }
        }
      }
      expect(calls.map(({ path }) => path)).toEqual(
        duringSignOut ? ['/me', '/auth/sign-out', '/me', '/me'] : ['/me', '/me'],
      );
    },
  );
}

test('a denied member sees pending, failed and successful sign-out feedback', async () => {
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', status: 403 },
    { method: 'POST', path: '/auth/sign-out', status: 503, delay: pending.promise },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  await user.click(await screen.findByRole('button', { name: 'Sign out' }));
  expect(screen.getByRole('button', { name: 'Signing out…' })).toHaveAttribute('aria-busy', 'true');
  pending.resolve();
  expect(await screen.findByText(/Something went wrong. Try again/)).toBeInTheDocument();
  routes.push({ method: 'POST', path: '/auth/sign-out', status: 204 });
  await user.click(screen.getByRole('button', { name: 'Sign out' }));
  expect(await screen.findByText('You are signed out.')).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
});

test.each([401, 403])('a stalled sign-out checks the session once without resubmitting (%s)', async (status) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', status: 403 },
    { method: 'POST', path: '/auth/sign-out', delay: deferred().promise },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/teams'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign out' })));
  expect(screen.getByRole('button', { name: 'Signing out…' })).toHaveAttribute('aria-disabled', 'true');
  const stalled = vi.mocked(fetch).mock.lastCall;
  routes.push({ path: '/me', status });

  await act(async () => vi.advanceTimersByTimeAsync(5000));

  expect(stalled?.[1]?.signal?.aborted).toBe(true);
  if (status === 401) {
    expect(screen.getByText('You are signed out.')).toBeInTheDocument();
  } else {
    expect(screen.getByRole('alert')).toHaveTextContent('You are still signed in. Try signing out again.');
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeEnabled();
  }
  expect(calls.map(({ path }) => path)).toEqual(['/me', '/auth/sign-out', '/me']);
});

test.each([
  { response: { failure: 'transport' }, reconciles: true, message: 'You are signed out.' },
  { response: { failure: 'body' }, reconciles: true, message: 'You are signed out.' },
  { response: { status: 504, body: { title: 'Gateway Timeout' } }, reconciles: true, message: 'You are signed out.' },
  { response: { status: 503, failure: 'body' }, reconciles: false, message: 'Something went wrong. Try again' },
] as const)(
  'sign-out distinguishes unconfirmed outcomes from confirmed rejections ($response)',
  async ({ response, reconciles, message }) => {
    const routes: FakeRoute[] = [
      { path: '/me', status: 403 },
      { method: 'POST', path: '/auth/sign-out', ...response },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/teams');
    const signOut = await screen.findByRole('button', { name: 'Sign out' });
    routes.push({ path: '/me', status: 401 });
    await user.click(signOut);
    expect(await screen.findByText(message, { exact: false })).toBeInTheDocument();
    expect(calls.map(({ path }) => path)).toEqual(
      reconciles ? ['/me', '/auth/sign-out', '/me'] : ['/me', '/auth/sign-out'],
    );
  },
);

test.each([401, 403])('session retries keep an unconfirmed sign-out tied to its result (%s)', async (status) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const stalled = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', status: 403 },
    { path: '/auth/sign-out', method: 'POST', failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/teams'));
  routes.push({ path: '/me', status: 401, delay: stalled.promise });
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign out' })));
  const check = vi.mocked(fetch).mock.lastCall;
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(check?.[1]?.signal?.aborted).toBe(true);
  expect(screen.getByRole('heading', { name: 'Session unavailable' })).toBeInTheDocument();
  const unavailable = 'Sign-out could not be confirmed. Check your connection and retry the session check.';
  expect(screen.getByText(unavailable)).toBeInTheDocument();

  const retry = deferred();
  routes.push({ path: '/me', status: 503, delay: retry.promise });
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Try again' })));
  expect(screen.getByRole('button', { name: 'Checking session…' })).toHaveAttribute('aria-busy', 'true');
  expect(screen.getByText('Checking session…', { selector: '[aria-live="polite"]' })).toBeInTheDocument();
  expect(screen.queryByText(unavailable)).not.toBeInTheDocument();
  await act(async () => retry.resolve());
  expect(screen.queryByText('Checking session…', { selector: '[aria-live="polite"]' })).not.toBeInTheDocument();
  expect(screen.getByText(unavailable)).toBeInTheDocument();

  routes.push({
    path: '/me',
    status,
    body:
      status === 401
        ? { type: 'https://herberger.app/problems/unauthenticated', title: 'You need to sign in.', status }
        : {
            type: 'https://herberger.app/problems/forbidden',
            title: "You don't have access to this.",
            status,
            detail: "Your account doesn't have administrator access. Ask Ada Admin if you need it.",
            contact: 'Ada Admin',
          },
  });
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Try again' })));
  if (status === 401) {
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('You are signed out.');
  } else {
    expect(screen.getByRole('heading', { name: 'No permission' })).toBeInTheDocument();
    expect(screen.getByText(/Ask Ada Admin/)).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('You are still signed in. Try signing out again.');
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeEnabled();
  }
  await act(async () => stalled.resolve());
  expect(screen.getByRole('heading', { name: status === 401 ? 'Sign in' : 'No permission' })).toBeInTheDocument();
  expect(calls.map(({ method, path }) => `${method} ${path}`)).toEqual([
    'GET /me',
    'POST /auth/sign-out',
    'GET /me',
    'GET /me',
    'GET /me',
  ]);
});

test.each([
  ['invitation', 'after navigation'],
  ['invitation', 'after sign-out'],
  ['team creation', 'after signing in again'],
] as const)('an in-flight %s only publishes to its own session %s', async (operation, when) => {
  const response = deferred();
  const invitation = operation === 'invitation';
  const email = 'private-invite@example.org';
  const teamName = 'Private club team';
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/members', body: page([]) },
    { path: '/teams', body: page([]) },
    { method: 'POST', path: '/auth/sign-out', status: 204 },
    {
      method: 'PATCH',
      path: '/me/notification-settings',
      status: 400,
      body: { title: 'Club notification settings could not be saved. Try again.' },
      delay: response.promise,
    },
    {
      method: 'POST',
      path: invitation ? '/members/invitations' : '/teams',
      status: 201,
      body: invitation
        ? { id: 'invited', email, displayName: 'Invited member', status: 'invited' }
        : { id: 'created', name: teamName, archived: false },
      delay: response.promise,
    },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp(invitation ? '/members' : '/teams');
  if (invitation) {
    await user.type(await screen.findByLabelText('Email address'), email);
    await user.type(screen.getByLabelText('Name'), 'Invited member');
  } else {
    await user.type(await screen.findByLabelText('Team name'), teamName);
  }
  await user.click(screen.getByRole('button', { name: invitation ? 'Send invitation' : 'Create team' }));
  expect(screen.getByRole('button', { name: invitation ? 'Queueing…' : 'Creating…' })).toHaveAttribute(
    'aria-busy',
    'true',
  );

  await user.click(screen.getByRole('link', { name: 'Settings' }));
  const save = await screen.findByRole('button', { name: 'Save settings' });
  await user.click(save);
  expect(save).toHaveAttribute('aria-busy', 'true');

  if (when !== 'after navigation') {
    await user.click(screen.getByRole('button', { name: 'Sign out' }));
    await screen.findByRole('heading', { name: 'Sign in' });
    expect(screen.getByRole('status')).toHaveTextContent('You are signed out.');
    if (when === 'after signing in again') {
      routes.push({ method: 'POST', path: '/auth/sign-in', status: 204 });
      await user.type(screen.getByLabelText('Email address'), administrator.email);
      await user.type(screen.getByLabelText('Password'), 'test password');
      await user.click(screen.getByRole('button', { name: 'Sign in' }));
      await screen.findByRole('heading', { name: 'Members' });
    }
  }

  await act(async () => response.resolve());
  if (when === 'after navigation') {
    expect(screen.getByRole('status')).toHaveTextContent(`Invitation email queued for ${email}.`);
    expect(screen.getByRole('alert')).toHaveTextContent('Club notification settings could not be saved. Try again.');
  } else {
    const status = screen.getByRole('status');
    if (when === 'after sign-out') expect(status).toHaveTextContent('You are signed out.');
    else expect(status).toBeEmptyDOMElement();
    expect(status).not.toHaveTextContent(invitation ? email : teamName);
    expect(screen.getByRole('alert')).toBeEmptyDOMElement();
  }
});

test.each([
  ['save', 'during confirmation'],
  ['status check', 'during confirmation'],
  ['save', 'after sign-out'],
  ['status check', 'after signing in again'],
] as const)('a settings %s response %s cannot replace the authoritative session', async (operation, when) => {
  const preference = deferred();
  const signOut = deferred();
  const changed = { ...administrator, notificationEmailsEnabled: false };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    {
      method: 'PATCH',
      path: '/me/notification-settings',
      ...(operation === 'save' ? { body: changed, delay: preference.promise } : { status: 502 }),
    },
    { method: 'POST', path: '/auth/sign-out', status: 502 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/settings');
  await user.click(await screen.findByRole('checkbox', { name: 'Send me notification emails' }));
  if (operation === 'status check') routes.push({ path: '/me', body: changed, delay: preference.promise });
  await user.click(screen.getByRole('button', { name: 'Save settings' }));
  await screen.findByRole('button', { name: operation === 'save' ? 'Saving…' : 'Checking saved preference…' });

  routes.push({ path: '/me', status: 401, delay: signOut.promise });
  await user.click(screen.getByRole('button', { name: 'Sign out' }));
  await waitFor(() => expect(calls.at(-1)?.path).toBe('/me'));
  const confirmation = vi.mocked(fetch).mock.lastCall?.[1]?.signal;

  if (when === 'during confirmation') {
    await act(async () => preference.resolve());
    expect(confirmation?.aborted).toBe(false);
    expect(screen.getByText('Last confirmed preference: On.')).toBeInTheDocument();
  }
  await act(async () => signOut.resolve());
  await screen.findByRole('heading', { name: 'Sign in' });
  expect(screen.getByText('You are signed out.')).toBeInTheDocument();

  if (when === 'after signing in again') {
    routes.push({ method: 'POST', path: '/auth/sign-in', status: 204 }, { path: '/me', body: administrator });
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    await user.click(await screen.findByRole('link', { name: 'Settings' }));
  }
  if (when !== 'during confirmation') await act(async () => preference.resolve());
  expect(screen.queryByText('You will no longer receive notification emails.')).not.toBeInTheDocument();
  if (when === 'after signing in again') {
    expect(screen.getByText('Last confirmed preference: On.')).toBeInTheDocument();
  } else {
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  }
});

test.each(['initial load', 'sign-in'])('a failed session check after %s can be retried', async (when) => {
  const routes: FakeRoute[] = [
    { path: '/me', status: when === 'sign-in' ? 401 : 503 },
    { path: '/teams', body: page([]) },
    { method: 'POST', path: '/auth/sign-in', status: 204 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/teams');
  if (when === 'sign-in') {
    await screen.findByRole('heading', { name: 'Sign in' });
    routes.push({ path: '/me', status: 503 });
    await user.type(screen.getByLabelText('Email address'), 'ada@example.org');
    await user.type(screen.getByLabelText('Password'), 'test password');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
  }
  await screen.findByRole('heading', { name: 'Session unavailable' });
  routes.push({ path: '/me', body: administrator });
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('heading', { name: 'Teams' })).toBeInTheDocument();
  expect(calls.filter((call) => call.path === '/auth/sign-in')).toHaveLength(when === 'sign-in' ? 1 : 0);
});

test.each(['administrator', 'coach', 'unavailable', 'signed out', 'rejected'] as const)(
  'sign-in uses the authoritative session only after an accepted or lost response (%s)',
  async (outcome) => {
    const routes: FakeRoute[] = [
      { path: '/me', status: 401 },
      { path: '/teams', body: page([]) },
      outcome === 'rejected'
        ? {
            method: 'POST',
            path: '/auth/sign-in',
            status: 401,
            body: { title: 'Sign-in failed', detail: 'Check your email address and password.' },
          }
        : { method: 'POST', path: '/auth/sign-in', failure: 'transport' },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/teams');
    await screen.findByRole('heading', { name: 'Sign in' });
    routes.push(
      outcome === 'unavailable'
        ? { path: '/me', status: 503 }
        : outcome === 'coach'
          ? { path: '/me', status: 403, body: { title: 'No permission', contact: 'Ada Admin' } }
          : outcome === 'signed out'
            ? { path: '/me', status: 401 }
            : { path: '/me', body: administrator },
    );
    await user.type(screen.getByLabelText('Email address'), administrator.email);
    await user.type(screen.getByLabelText('Password'), 'test password');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    if (outcome === 'unavailable') {
      await screen.findByRole('heading', { name: 'Session unavailable' });
      expect(calls.some(({ path }) => path === '/teams')).toBe(false);
      expect(screen.queryByLabelText('Password')).not.toBeInTheDocument();
      routes.push({ path: '/me', body: administrator });
      await user.click(screen.getByRole('button', { name: 'Try again' }));
    }
    if (outcome === 'coach') {
      await screen.findByRole('heading', { name: 'No permission' });
      expect(screen.getByText(/Ask Ada Admin/)).toBeInTheDocument();
    } else if (outcome === 'rejected' || outcome === 'signed out') {
      expect(
        await screen.findByText(
          outcome === 'rejected' ? /Check your email address and password/ : /No signed-in session/,
        ),
      ).toBeInTheDocument();
      expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    } else {
      await screen.findByRole('heading', { name: 'Teams' });
    }
    expect(calls.filter(({ path }) => path === '/auth/sign-in')).toHaveLength(1);
    expect(calls.filter(({ path }) => path === '/me')).toHaveLength(
      outcome === 'rejected' ? 1 : outcome === 'unavailable' ? 3 : 2,
    );
  },
);

test.each(['initial load', 'sign-in'])(
  'a stalled session check after %s times out and can be retried',
  async (when) => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const late = deferred();
    const stalled: FakeRoute = { path: '/me', status: 401, delay: late.promise };
    const routes: FakeRoute[] = [
      when === 'sign-in' ? { path: '/me', status: 401 } : stalled,
      { path: '/teams', body: page([]) },
      { method: 'POST', path: '/auth/sign-in', status: 204 },
    ];
    const calls = fakeApi(routes);
    await act(async () => renderApp('/teams'));
    if (when === 'sign-in') {
      routes.push(stalled);
      fireEvent.change(screen.getByLabelText('Email address'), { target: { value: 'ada@example.org' } });
      fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'test password' } });
      await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign in' })));
      expect(screen.getByRole('button', { name: 'Signing in…' })).toBeInTheDocument();
    } else {
      expect(screen.getByText('Loading…')).toBeInTheDocument();
    }
    const lastFetch = vi.mocked(fetch).mock.lastCall;
    await act(async () => vi.advanceTimersByTimeAsync(5000));
    expect(lastFetch?.[1]?.signal?.aborted).toBe(true);
    expect(screen.getByRole('heading', { name: 'Session unavailable' })).toBeInTheDocument();
    expect(within(screen.getByRole('main')).getByRole('alert')).toHaveTextContent(
      'Check your connection and try again.',
    );
    expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();

    routes.push({ path: '/me', body: administrator });
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Try again' })));
    expect(screen.getByRole('heading', { name: 'Teams' })).toBeInTheDocument();
    await act(async () => late.resolve());
    expect(screen.getByRole('heading', { name: 'Teams' })).toBeInTheDocument();
    expect(calls.filter((call) => call.path === '/auth/sign-in')).toHaveLength(when === 'sign-in' ? 1 : 0);
  },
);
