import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, assert, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { expectModalDenial, expectModalFailure, renderApp } from '../../test/renderApp';

const backgroundRegion = { name: 'Background operations' };
const background = () => within(screen.getByRole('region', backgroundRegion));
const findBackground = async () => within(await screen.findByRole('region', backgroundRegion));

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
  sessionStorage.clear();
});

const video = {
  id: '00000000-0000-0000-0000-0000000000v1',
  matchId: '00000000-0000-0000-0000-0000000000m1',
  matchTitle: 'Home game',
  teamName: 'U17',
  originalFileName: 'game.mkv',
  inspectionState: 'accepted',
  sizeBytes: 1_500_000_000,
  createdAt: '2026-01-01T10:00:00Z',
  version: 4,
};

test.each([
  ['receipt check', /prior\.mkv: The receipt check is unavailable/],
  ['cleanup check', /prior\.mkv: Cleanup status is unavailable/],
  ['cleanup retry', /prior\.mkv: .*Retrying after a storage error/],
  ['email retry check', /Email to coach@example.org: Delivery status is unavailable/],
  ['storage write', /This tab could not save Background operations progress/],
] as const)('a background %s failure announces only fresh modal updates', async (kind, message) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const receipt = kind === 'receipt check';
  const email = kind === 'email retry check' || kind === 'storage write';
  const progress = { status: 'pending', totalObjects: 2, remainingObjects: 2 };
  const operation = email
    ? { kind: 'email', id: 'delivery', retryId: 'retry', label: 'coach@example.org', status: 'queued' }
    : {
        kind: 'media',
        id: 'deletion',
        label: 'prior.mkv',
        ...(receipt ? { confirmBy: 0, unconfirmed: true } : { progress }),
      };
  sessionStorage.setItem(`herberger.management.operations.${administrator.id}`, JSON.stringify([operation]));
  const path = email ? '/email-deliveries/delivery/retries/retry' : '/media-deletions/deletion';
  const healthy = { path, body: email ? { status: 'queued' } : progress };
  const failing =
    kind === 'cleanup retry' ? { path, body: { ...progress, status: 'retrying' } } : { path, status: 503 };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
  ];
  let storageFailed = false;
  const setItem = Storage.prototype.setItem;
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(function (this: Storage, key, value) {
    if (storageFailed) throw new DOMException('Storage is full', 'QuotaExceededError');
    setItem.call(this, key, value);
  });
  const setFailure = (failed: boolean) => {
    storageFailed = failed && kind === 'storage write';
    routes.push(failed && kind !== 'storage write' ? failing : healthy);
  };
  setFailure(false);
  fakeApi(routes);
  await act(async () => renderApp('/media'));
  const tick = (ms = receipt ? 5000 : 1000) => act(async () => vi.advanceTimersByTimeAsync(ms));
  const open = () => {
    fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
    return screen.getByRole('dialog', { name: 'Delete video' });
  };
  const dialog = open();
  const cancel = within(dialog).getByRole('button', { name: 'Cancel' });
  expect(within(dialog).queryByText(message)).not.toBeInTheDocument();
  setFailure(true);
  await tick();
  const fresh = expectModalFailure(dialog, message, true);
  if (kind === 'cleanup retry') {
    routes.push({ path, body: { ...progress, status: 'retrying', remainingObjects: 1 } });
  }
  const replay = vi.fn();
  const observer = new MutationObserver(replay);
  observer.observe(fresh, { childList: true, characterData: true, subtree: true });
  await tick();
  observer.disconnect();
  expect(replay).not.toHaveBeenCalled();
  expect(expectModalFailure(dialog, message, true)).toBe(fresh);
  if (kind === 'cleanup retry') {
    const progress = within(dialog).getByText('prior.mkv: 1 of 2 stored files removed.');
    expect(progress.closest('[aria-live="polite"]')).not.toBeNull();
  }
  expect(cancel).toHaveFocus();
  fireEvent.click(cancel);
  const reopened = open();
  expectModalFailure(reopened, message, false);
  await tick();
  expectModalFailure(reopened, message, false);
  setFailure(false);
  await tick();
  expect(within(reopened).queryByText(message)).not.toBeInTheDocument();
  // A successful receipt check moves the operation into cleanup rather than checking the receipt again.
  if (!receipt) {
    setFailure(true);
    await tick();
    expectModalFailure(reopened, message, true);
  }
  expect(within(reopened).getByRole('button', { name: 'Cancel' })).toHaveFocus();
});

test('videos list their match, team, status and size', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
  ]);
  renderApp('/media');
  expect(await screen.findByRole('cell', { name: 'game.mkv' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Home game' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Accepted' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: /^1[.,]5 GB$/ })).toBeInTheDocument();
});

test('an unavailable tracking read warns after reload without replaying a video deletion', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const deletion = {
    id: '00000000-0000-4000-8000-000000000002',
    status: 'pending',
    discovering: false,
    totalObjects: 2,
    remainingObjects: 2,
  } as const;
  vi.spyOn(crypto, 'randomUUID').mockReturnValue(deletion.id);
  const path = `/media-deletions/${deletion.id}`;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    { method: 'DELETE', path: `/videos/${video.id}`, status: 202, body: deletion },
    { path, body: deletion },
  ]);
  const started = await act(async () => renderApp('/media'));
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Delete video', hidden: true }));
  await act(async () => fireEvent.click(dialog.getByRole('button', { name: 'Delete video', hidden: true })));
  expect(background().getByText(/0 of 2 stored files removed/)).toBeVisible();
  started.unmount();

  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new DOMException('Storage is disabled', 'SecurityError');
  });
  await act(async () => renderApp('/media'));
  const warning = background().getByRole('alert');
  expect(warning).toHaveTextContent('This tab could not read saved Background operations progress.');
  expect(warning).toHaveTextContent(/Check Media.*Platform operator/);
  expect(warning).toHaveTextContent(/does not mean.*failed.*Do not resubmit/);
  expect(background().queryByText(/game\.mkv/)).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  expectModalFailure(
    screen.getByRole('dialog', { name: 'Delete video' }),
    /This tab could not read saved Background operations progress/,
    false,
  );
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(0);
  expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
});

test('deleting a video hides it immediately and resumes retry and cleanup tracking after navigation and reload', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const deletion = {
    id: '00000000-0000-4000-8000-000000000002',
    status: 'pending',
    discovering: false,
    totalObjects: 2,
    remainingObjects: 2,
  } as const;
  vi.spyOn(crypto, 'randomUUID').mockReturnValue(deletion.id);
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    { path: '/teams', body: page([]) },
    { method: 'DELETE', path: `/videos/${video.id}`, status: 202, body: deletion },
    { path: `/media-deletions/${deletion.id}`, body: deletion },
  ];
  const calls = fakeApi(routes);
  const started = await act(async () => renderApp('/media'));
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = screen.getByRole('dialog', { name: 'Delete video', hidden: true });
  expect(dialog).toHaveTextContent(
    'Any active analyses are withdrawn, and their jobs lose Platform access immediately.',
  );
  expect(dialog).toHaveTextContent(
    'The video, its prepared copy and its artifacts are removed from storage in the background.',
  );
  expect(dialog).toHaveTextContent("This can't be undone.");
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);

  await act(async () => fireEvent.click(within(dialog).getByRole('button', { name: 'Delete video', hidden: true })));

  expect(screen.getByRole('status')).toHaveTextContent(
    'game.mkv was removed from coach access. Storage cleanup is queued.',
  );
  expect(background().getByText(/0 of 2 stored files removed/)).toBeInTheDocument();
  expect(screen.queryByRole('cell', { name: 'game.mkv' })).not.toBeInTheDocument();
  expect(calls.find((c) => c.method === 'DELETE')?.headers['If-Match']).toBe('"4"');
  await act(async () => fireEvent.click(screen.getByRole('link', { name: 'Teams' })));
  expect(background().getByText(/0 of 2 stored files removed/)).toBeInTheDocument();
  started.unmount();
  const failed = await act(async () => renderApp('/teams'));
  routes.push({
    path: `/media-deletions/${deletion.id}`,
    body: { ...deletion, status: 'retrying', remainingObjects: 1 },
  });
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(background().getByText(/1 of 2 stored files removed/)).toBeInTheDocument();
  expect(screen.getByRole('alert')).toHaveTextContent('If this persists, tell the Platform operator.');
  await act(async () => fireEvent.click(screen.getByRole('link', { name: 'Media' })));
  expect(background().getByText(/1 of 2 stored files removed/)).toBeInTheDocument();
  failed.unmount();
  const resumed = await act(async () => renderApp('/teams'));
  expect(background().getByText(/1 of 2 stored files removed/)).toBeInTheDocument();
  const polls = () => calls.filter((call) => call.path === `/media-deletions/${deletion.id}`).length;
  const beforeRetryPoll = polls();
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(polls()).toBeGreaterThan(beforeRetryPoll);
  expect(screen.getByRole('alert')).toBeEmptyDOMElement();
  routes.push({
    path: `/media-deletions/${deletion.id}`,
    body: { ...deletion, status: 'completed', remainingObjects: 0 },
  });
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(screen.getByText('game.mkv: storage cleanup complete.')).toBeInTheDocument();
  resumed.unmount();
  await act(async () => renderApp('/teams'));
  expect(screen.getByText('game.mkv: Storage cleanup complete.')).toBeInTheDocument();
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
});

test.each([
  ['receipt', 401, 5000, /The receipt check is unavailable/, false],
  ['cleanup', 403, 1000, /Cleanup status is unavailable/, false],
  ['receipt with stalled body', 401, 5000, /The receipt check is unavailable/, true],
  ['cleanup with stalled body', 403, 1000, /Cleanup status is unavailable/, true],
] as const)(
  'media %s checks pause after HTTP %i and recover the same operation after sign-in',
  async (stage, status, tick, temporaryError, stalls) => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const deletion = {
      id: '00000000-0000-4000-8000-000000000002',
      status: 'pending',
      discovering: false,
      totalObjects: 2,
      remainingObjects: 2,
    } as const;
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(deletion.id);
    const path = `/media-deletions/${deletion.id}`;
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/videos', body: page([video, { ...video, id: 'other', originalFileName: 'other.mkv' }]) },
      stage.startsWith('receipt')
        ? { method: 'DELETE', path: `/videos/${video.id}`, failure: 'transport' }
        : { method: 'DELETE', path: `/videos/${video.id}`, status: 202, body: deletion },
      { path, status: 503 },
    ];
    const calls = fakeApi(routes);
    const started = await act(async () => renderApp('/media'));
    fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
    const dialog = within(screen.getByRole('dialog', { name: 'Delete video', hidden: true }));
    await act(async () => fireEvent.click(dialog.getByRole('button', { name: 'Delete video', hidden: true })));

    await act(async () => vi.advanceTimersByTimeAsync(tick));
    expect(background().getByText(temporaryError)).toHaveTextContent(/game\.mkv: .*automatically/);
    const openOther = () =>
      fireEvent.click(screen.getByRole('button', { name: 'Delete video other.mkv of Home game' }));
    openOther();
    const other = screen.getByRole('dialog', { name: 'Delete video' });
    const cancel = within(other).getByRole('button', { name: 'Cancel' });
    const pending = deferred();
    routes.push({ path, status, body: { title: 'Denied' }, ...(stalls && { bodyDelay: pending.promise }) });
    await act(async () => vi.advanceTimersByTimeAsync(tick));
    if (stalls) await act(async () => vi.advanceTimersByTimeAsync(5000));
    const denial = background().getByRole('alert');
    expect(denial).toHaveTextContent(
      status === 401 ? 'Sign in again to view the deletion receipt' : 'Ask one of the club’s administrators',
    );
    expect(denial).toHaveTextContent(
      stage.startsWith('receipt')
        ? 'It is not known whether the Platform accepted the original deletion request.'
        : 'The Platform accepted the deletion, but storage cleanup status could not be checked.',
    );
    expect(denial).not.toHaveTextContent('game.mkv');
    const context = stage.startsWith('receipt') ? /original deletion request/ : /storage cleanup status/;
    const feedback = expectModalDenial(other, context);
    expect(feedback.getByText(context)).not.toHaveTextContent('game.mkv');
    if (status === 401) {
      expect(feedback.getByRole('link', { name: 'Sign in again' })).toHaveAttribute('href', '/sign-in');
    } else {
      expect(feedback.getByText(/Ask one of the club’s administrators/)).toBeVisible();
    }
    expect(cancel).toHaveFocus();
    fireEvent.click(cancel);
    openOther();
    const reopened = screen.getByRole('dialog', { name: 'Delete video' });
    expect(within(reopened).queryByText(context)).not.toBeInTheDocument();
    fireEvent.click(within(reopened).getByRole('button', { name: 'Cancel' }));
    expect(background().queryByText(/automatically/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Retry deletion/ })).not.toBeInTheDocument();
    await act(async () => pending.resolve());
    await act(async () => vi.advanceTimersByTimeAsync(15_000));
    expect(calls.filter((call) => call.path === path)).toHaveLength(2);
    expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);

    started.unmount();
    routes.push({ path, body: { ...deletion, status: 'completed', remainingObjects: 0 } });
    await act(async () => renderApp('/media'));
    await act(async () => vi.advanceTimersByTimeAsync(tick));
    expect(background().getByText('game.mkv: Storage cleanup complete.')).toBeInTheDocument();
    expect(calls.filter((call) => call.path === path)).toHaveLength(3);
    expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
  },
);

test('a stale video shows the conflict and reloads the list', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    {
      method: 'DELETE',
      path: `/videos/${video.id}`,
      status: 409,
      body: { title: 'Conflict', status: 409, detail: 'This video changed. Reload and try again.' },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/media');
  await user.click(await screen.findByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete video', hidden: true });
  await user.click(within(dialog).getByRole('button', { name: 'Delete video', hidden: true }));

  expect(await screen.findByRole('alert')).toHaveTextContent('This video changed.');
  await vi.waitFor(() =>
    expect(calls.filter((c) => c.method === 'GET' && c.path.startsWith('/videos'))).toHaveLength(2),
  );
});

test.each([
  'access denial',
  'antiforgery rejection',
  'rejected resubmission',
  'ended session success',
  'receipt denial before acceptance',
  'receipt denial before completed acceptance',
  'receipt denial before rejection',
])('deletion receipt recovery after %s', async (response) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const id = '00000000-0000-4000-8000-000000000002';
  const receipt = { id, status: 'completed', totalObjects: 2, remainingObjects: 0 };
  const late = deferred();
  vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
  const target = `/videos/${video.id}`;
  const path = `/media-deletions/${id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    { method: 'DELETE', path: target, failure: 'transport' },
    { path, status: 404 },
  ];
  const calls = fakeApi(routes);
  const deletions = () => calls.filter(({ method }) => method === 'DELETE').map(({ path }) => path);
  const checks = () => calls.filter((call) => call.path === path);
  const confirm = () =>
    act(async () =>
      fireEvent.click(
        within(screen.getByRole('dialog', { name: 'Delete video', hidden: true })).getByRole('button', {
          name: 'Delete video',
          hidden: true,
        }),
      ),
    );
  const started = await act(async () => renderApp('/media'));
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  await confirm();
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(background().getByText(/No receipt was found/)).toBeInTheDocument();
  expect(checks()).toHaveLength(1);

  const receiptDenied = response.startsWith('receipt denial');
  const completed = response === 'receipt denial before completed acceptance';
  const accepted = completed || response === 'receipt denial before acceptance';
  routes.push(
    response === 'ended session success'
      ? { method: 'DELETE', path: target, status: 202, body: receipt, delay: late.promise }
      : {
          method: 'DELETE',
          path: target,
          status: accepted
            ? 202
            : response === 'access denial'
              ? 401
              : response === 'antiforgery rejection'
                ? 403
                : 422,
          ...(accepted && { body: completed ? receipt : { ...receipt, status: 'pending', remainingObjects: 2 } }),
          ...(response === 'antiforgery rejection' && {
            body: { title: 'Forbidden', detail: 'The request could not be verified. Reload the page and try again.' },
          }),
          ...(receiptDenied && { delay: late.promise }),
        },
  );
  fireEvent.click(screen.getByRole('button', { name: 'Retry deletion game.mkv of Home game' }));
  await confirm();
  if (receiptDenied) {
    routes.push({ path, status: 401 });
    await act(async () => vi.advanceTimersByTimeAsync(1000));
    expect(background().getByRole('alert')).toHaveTextContent('Sign in again to view the deletion receipt');

    await act(async () => late.resolve());
    expect(background().getByRole('alert')).toHaveTextContent(
      accepted
        ? 'The Platform accepted the deletion, but storage cleanup status could not be checked.'
        : 'It is not known whether the Platform accepted the original deletion request.',
    );
    expect(screen.getByRole('region', { name: 'Background operations' })).not.toHaveTextContent('game.mkv');
    expect(background().queryByRole('button', { name: /Dismiss/ })).not.toBeInTheDocument();
    expect(
      screen.queryByText(/was removed from coach access|rejected the resubmission|keep checking/i),
    ).not.toBeInTheDocument();
    expect(screen.getByTestId('background-progress')).toBeEmptyDOMElement();
    await act(async () => vi.advanceTimersByTimeAsync(15_000));
    expect(checks()).toHaveLength(2);

    started.unmount();
    await act(async () => renderApp('/media'));
    if (accepted && !completed) {
      expect(background().getByText('game.mkv: 0 of 2 stored files removed.')).toBeInTheDocument();
    }
  } else if (response === 'access denial') {
    const denial = background().getByRole('alert');
    expect(denial).toHaveTextContent('Sign in again to view the deletion receipt');
    expect(denial).toHaveTextContent('It is not known whether the Platform accepted the original deletion request.');
    expect(denial).not.toHaveTextContent('game.mkv');
    expect(screen.queryByRole('button', { name: /Retry deletion/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' })).toBeDisabled();
    await act(async () => vi.advanceTimersByTimeAsync(15_000));
    expect(checks()).toHaveLength(1);
    started.unmount();
    await act(async () => renderApp('/media'));
  } else if (response === 'ended session success') {
    routes.push({ method: 'POST', path: '/auth/sign-out', status: 204 });
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign out' })));
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    routes.push({ method: 'POST', path: '/auth/sign-in', status: 204 }, { path: '/teams', body: page([]) });
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign in' })));
    expect(background().queryByText(/Storage cleanup complete/)).not.toBeInTheDocument();
    await act(async () => late.resolve());
    expect(background().queryByText(/Storage cleanup complete/)).not.toBeInTheDocument();
  } else {
    expect(screen.getByRole('alert')).toHaveTextContent(
      response === 'antiforgery rejection'
        ? 'Reload the page and try again. This tab will keep checking whether the Platform accepted the original request.'
        : 'The Platform rejected the resubmission. This tab will keep checking whether it accepted the original request.',
    );
    expect(background().getByText(/Checking whether the Platform accepted the request/)).toBeInTheDocument();
  }
  routes.push({ path, body: receipt });
  await act(async () => vi.advanceTimersByTimeAsync(accepted ? 1000 : 5000));
  expect(background().getByText('game.mkv: Storage cleanup complete.')).toBeInTheDocument();
  expect(checks()).toHaveLength(receiptDenied && !completed ? 3 : 2);
  const original = `${target}?operationId=${id}`;
  expect(deletions()).toEqual([original, original]);
});

test.each(['in place', 'after reload'])('a late video deletion receipt is recovered %s', async (recovery) => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  const response = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    { method: 'DELETE', path: `/videos/${video.id}`, status: 202, delay: response.promise },
  ];
  const calls = fakeApi(routes);
  const started = await act(async () => renderApp('/media'));
  const announcement = () => screen.getByTestId('background-progress');
  expect(announcement()).toHaveAttribute('aria-live', 'polite');
  expect(announcement()).toBeEmptyDOMElement();
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = screen.getByRole('dialog', { name: 'Delete video', hidden: true });
  fireEvent.click(within(dialog).getByRole('button', { name: 'Delete video', hidden: true }));
  expect(within(dialog).getByRole('button', { name: /Deleting/, hidden: true })).toHaveAttribute('aria-busy', 'true');
  const id = calls.find((call) => call.method === 'DELETE')?.path.split('operationId=')[1];
  expect(id).toBeTruthy();
  const path = `/media-deletions/${id}`;
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(announcement()).toHaveTextContent('game.mkv: Checking whether the Platform accepted the request.');
  routes.push({ path, status: 503 });
  vi.setSystemTime(Date.now() + 29_000);
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(screen.getByRole('alert')).toHaveTextContent('The Platform has not confirmed the request');
  expect(screen.queryByRole('dialog', { name: 'Delete video', hidden: true })).not.toBeInTheDocument();
  if (recovery === 'after reload') {
    started.unmount();
    await act(async () => renderApp('/media'));
  }
  expect(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' })).toBeDisabled();
  expect(screen.getByText(/This tab will keep checking automatically/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Dismiss result/ })).not.toBeInTheDocument();
  const listReads = () => calls.filter((call) => call.method === 'GET' && call.path.startsWith('/videos?')).length;
  const beforeReceipt = listReads();
  routes.push(
    { path: '/videos', body: page([]) },
    { path, body: { id, status: 'pending', discovering: true, totalObjects: 2, remainingObjects: 0 } },
  );
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(screen.queryByRole('button', { name: 'Delete video game.mkv of Home game' })).not.toBeInTheDocument();
  expect(listReads()).toBe(beforeReceipt + 1);
  expect(announcement()).toHaveTextContent('game.mkv: Finding related files. 2 stored files removed so far.');
  expect(screen.queryByText(/2 of 2 stored files removed|storage cleanup complete/i)).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Dismiss result/ })).not.toBeInTheDocument();
  routes.push({ path, body: { id, status: 'pending', discovering: false, totalObjects: 3, remainingObjects: 1 } });
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(announcement()).toHaveTextContent('game.mkv: 2 of 3 stored files removed.');
  const pollCount = calls.filter((call) => call.path === path).length;
  const changed = vi.fn();
  const observer = new MutationObserver(changed);
  observer.observe(announcement(), { childList: true, characterData: true, subtree: true });
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  observer.disconnect();
  expect(calls.filter((call) => call.path === path)).toHaveLength(pollCount + 1);
  expect(changed).not.toHaveBeenCalled();
  routes.push({ path, body: { id, status: 'completed', discovering: false, totalObjects: 3, remainingObjects: 0 } });
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(screen.getByText('game.mkv: storage cleanup complete.')).toBeInTheDocument();
  expect(announcement()).toBeEmptyDOMElement();
  expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
});

test('a denied video list suppresses late deletion feedback until an authorized session recovers the receipt', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const listDenial = deferred();
  const acceptance = deferred();
  const id = '00000000-0000-4000-8000-000000000003';
  vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(id);
  const path = `/media-deletions/${id}`;
  const receipt = { id, status: 'pending', totalObjects: 2, remainingObjects: 2 };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video], 'next') },
    { path: /cursor=next/, status: 403, delay: listDenial.promise },
    { method: 'DELETE', path: `/videos/${video.id}`, status: 202, body: receipt, delay: acceptance.promise },
  ];
  const calls = fakeApi(routes);
  const started = await act(async () => renderApp('/media'));
  fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = screen.getByRole('dialog', { name: 'Delete video', hidden: true });
  await act(async () => fireEvent.click(within(dialog).getByRole('button', { name: 'Delete video', hidden: true })));
  await act(async () => listDenial.resolve());
  expect(background().getByRole('alert')).toHaveTextContent('It is not known whether the Platform accepted');

  await act(async () => acceptance.resolve());
  expect(background().getByRole('alert')).toHaveTextContent('The Platform accepted the deletion');
  expect(screen.queryByText(/game\.mkv/i)).not.toBeInTheDocument();
  expect(screen.getByTestId('background-progress')).toBeEmptyDOMElement();
  await act(async () => vi.advanceTimersByTimeAsync(6000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(0);

  started.unmount();
  routes.push({ path: '/videos', body: page([]) }, { path, body: { ...receipt, status: 'completed' } });
  await act(async () => renderApp('/media'));
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(background().getByText('game.mkv: Storage cleanup complete.')).toBeInTheDocument();
  expect(calls.filter((call) => call.path === path)).toHaveLength(1);
  expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
});

test.each([200, 401, 503])('a video retry confirmation is retired when its receipt returns HTTP %i', async (status) => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  const id = '00000000-0000-4000-8000-000000000002';
  vi.spyOn(crypto, 'randomUUID').mockReturnValue(id);
  const path = `/media-deletions/${id}`;
  const target = `/videos/${video.id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    { method: 'DELETE', path: target, failure: 'transport' },
    { path, status: 404 },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/media'));
  const dialogName = { name: 'Delete video', hidden: true };
  const dialog = () => within(screen.getByRole('dialog', dialogName));
  fireEvent.click(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' }));
  await act(async () => fireEvent.click(dialog().getByRole('button', dialogName)));
  await act(async () => vi.advanceTimersByTimeAsync(5000));

  const retry = screen.getByRole('button', { name: 'Retry deletion game.mkv of Home game' });
  retry.focus();
  fireEvent.click(retry);
  expect(dialog().getByRole('button', { name: 'Cancel', hidden: true })).toHaveFocus();

  routes.push({ path, status, body: { id, status: 'completed', totalObjects: 1, remainingObjects: 0 } });
  await act(async () => vi.advanceTimersByTimeAsync(5000));

  expect(screen.queryByRole('dialog', dialogName)).not.toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Media' })).toHaveFocus();
  expect(calls.filter(({ method }) => method === 'DELETE').map(({ path }) => path)).toEqual([
    `${target}?operationId=${id}`,
  ]);
  if (status === 200) {
    expect(background().getByText('game.mkv: Storage cleanup complete.')).toBeVisible();
  } else if (status === 503) {
    const feedback = /The original deletion is still unconfirmed\. This tab will keep checking automatically\./;
    expect(background().getByText(feedback)).toBeVisible();
    expect(screen.getByRole('alert')).toHaveTextContent(feedback);
    expect(screen.queryByRole('button', { name: /Retry deletion/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Delete video game.mkv of Home game' })).toBeDisabled();

    routes.push({ path, body: { id, status: 'completed', totalObjects: 1, remainingObjects: 0 } });
    await act(async () => vi.advanceTimersByTimeAsync(5000));
    expect(background().getByText('game.mkv: Storage cleanup complete.')).toBeVisible();
    expect(calls.filter(({ path: request }) => request.startsWith('/media-deletions/')).at(-1)?.path).toBe(path);
    expect(calls.filter(({ method }) => method === 'DELETE')).toHaveLength(1);
  } else {
    const guidance = background().getByRole('alert');
    expect(guidance).toHaveTextContent('Sign in again to view the deletion receipt');
    expect(guidance).not.toHaveTextContent('game.mkv');
  }
});

test.each(['late receipt', 'competing deletion'])(
  'a deliberate video resubmission after reload reconciles a %s',
  async (result) => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    const target = `/videos/${video.id}`;
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/videos', body: page([video]) },
      { method: 'DELETE', path: target, failure: 'transport' },
    ];
    const calls = fakeApi(routes);
    const started = await act(async () => renderApp('/media'));
    const opener = () => screen.getByRole('button', { name: 'Delete video game.mkv of Home game' });
    const retry = () => screen.getByRole('button', { name: 'Retry deletion game.mkv of Home game' });
    const confirm = () =>
      within(screen.getByRole('dialog', { name: 'Delete video', hidden: true })).getByRole('button', {
        name: 'Delete video',
        hidden: true,
      });
    const deletions = () => calls.filter(({ method }) => method === 'DELETE').map(({ path }) => path);
    await act(async () => {
      fireEvent.click(opener());
    });
    await act(async () => {
      fireEvent.click(confirm());
    });
    const [original] = deletions();
    assert.isDefined(original);
    const id = original.split('operationId=')[1];
    const path = `/media-deletions/${id}`;
    routes.push({ path, status: 503 });
    await act(async () => vi.advanceTimersByTimeAsync(5000));
    expect(screen.getByText(/The receipt check is unavailable/)).toBeInTheDocument();
    expect(opener()).toBeDisabled();
    routes.push({ path, status: 404 });
    await act(async () => vi.advanceTimersByTimeAsync(5000));
    expect(screen.getAllByText(/No receipt was found/).length).toBeGreaterThan(0);
    expect(retry()).toBeEnabled();
    expect(retry()).toHaveTextContent('Retry deletion');
    started.unmount();
    await act(async () => renderApp('/media'));
    expect(deletions()).toEqual([original]);

    const targetCheck = deferred();
    routes.push(
      { method: 'DELETE', path: target, status: 404 },
      { path: `/videos?videoId=${video.id}&limit=1`, body: page([]), delay: targetCheck.promise },
    );
    fireEvent.click(retry());
    await act(async () => {
      fireEvent.click(confirm());
    });
    expect(deletions()).toEqual([original, original]);
    expect(screen.queryByText(/storage cleanup complete/)).not.toBeInTheDocument();
    await act(async () => vi.advanceTimersByTimeAsync(0));
    expect(calls.at(-1)?.path).toBe(`/videos?videoId=${video.id}&limit=1`);
    routes.push({ path: '/videos', body: page([]) });
    if (result === 'late receipt') {
      routes.push({ path, body: { id, status: 'completed', totalObjects: 2, remainingObjects: 0 } });
    }
    await act(async () => targetCheck.resolve());
    const operation = within(screen.getByRole('region', { name: 'Background operations' }));
    expect(operation.getByRole('button', { name: 'Dismiss result for game.mkv' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Delete video game.mkv of Home game' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry deletion game.mkv of Home game' })).not.toBeInTheDocument();
    if (result === 'late receipt') {
      expect(operation.getByText('game.mkv: Storage cleanup complete.')).toBeInTheDocument();
    } else {
      expect(operation.getByText(/No receipt was found and the item is no longer listed/)).toBeInTheDocument();
      expect(screen.queryByText(/storage cleanup complete/i)).not.toBeInTheDocument();
    }
    expect(calls.at(-1)?.path).toBe('/videos?limit=50');
    expect(deletions()).toEqual([original, original]);
  },
);
