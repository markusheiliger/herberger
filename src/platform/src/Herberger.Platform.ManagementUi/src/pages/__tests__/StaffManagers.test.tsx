import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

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
  expect(within(dialog).getByDisplayValue('hm_secret-value')).toBeInTheDocument();
  expect(dialog).toHaveTextContent('It is shown only once');
  expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
    displayName: 'Attic rig',
    contactEmail: 'attic@example.net',
  });

  const button = within(dialog).getByRole('button', { name: 'Copy secret', hidden: true });
  const status = within(dialog).getByRole('status', { hidden: true });
  await user.click(button);
  expect(button).toHaveAttribute('aria-busy', 'true');
  expect(button).toHaveAttribute('aria-disabled', 'true');
  expect(status).toHaveTextContent('Copying secret.');
  await user.click(button);
  await user.keyboard('{Enter}');
  expect(writeText).toHaveBeenCalledTimes(1);
  expect(writeText).toHaveBeenCalledWith('hm_secret-value');
  clipboard.resolve();
  expect(await within(dialog).findByText(message)).toBe(status);
  expect(status).not.toHaveTextContent('hm_secret-value');
  expect(button).toHaveAttribute('aria-busy', 'false');

  await user.click(within(dialog).getByRole('button', { name: 'I have stored the secret', hidden: true }));
  expect(screen.queryByDisplayValue('hm_secret-value')).not.toBeInTheDocument();
  expect(await screen.findByRole('cell', { name: 'Attic rig' })).toBeInTheDocument();
});

test('field errors appear next to their fields', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    {
      method: 'POST',
      path: '/staff-managers',
      status: 400,
      body: { title: 'Validation failed', status: 400, errors: { contactEmail: ['Enter a valid email address.'] } },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.type(await screen.findByLabelText(/^Name/), 'Rig');
  await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));
  expect(await screen.findByText('Enter a valid email address.')).toBeInTheDocument();
  expect(screen.getByLabelText(/^Contact email/)).toHaveAttribute('aria-invalid', 'true');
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

test('revoking needs confirmation that names the consequences', async () => {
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
  expect(dialog).toHaveTextContent('Its secret and job credentials stop working at once.');
  expect(dialog).toHaveTextContent('a revocation email will be queued for rig@example.net');
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Revoke', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent(
    'Garage rig lost access immediately. Open job attempts will be closed in the background. The revocation email is queued.',
  );
  expect(screen.getByRole('cell', { name: 'Revoked' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Revoke Garage rig' })).not.toBeInTheDocument();
  expect(screen.getByText('Closing open attempts.')).toBeInTheDocument();
  const path = `/staff-managers/${rig.id}`;
  routes.push({ path, body: { ...revoked, settlementStatus: 'retrying' } });
  expect(await screen.findByText(/The Platform will retry automatically/, {}, { timeout: 3000 })).toBeInTheDocument();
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
  expect(screen.getByText(/timed out.*Checking again automatically/)).toBeInTheDocument();
  expect(polls).toBe(1);

  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(screen.getByText('All open attempts closed.')).toBeInTheDocument();
  expect(screen.queryByText(/timed out/)).not.toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(10000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(1);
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
  expect(dialog.getByText(/Could not refresh this list/)).toBeInTheDocument();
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
});
