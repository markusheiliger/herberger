import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { expectModalDenial, expectModalFailure, renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
  sessionStorage.clear();
});

const failed = {
  id: '00000000-0000-0000-0000-0000000000a1',
  videoId: '00000000-0000-0000-0000-0000000000v1',
  videoFileName: 'derby.mp4',
  matchId: '00000000-0000-0000-0000-0000000000m1',
  matchTitle: 'Derby day',
  teamName: 'Under 12',
  requestedByName: 'Carl Coach',
  stage: 'failed',
  stageChangedAt: '2026-01-01T10:00:00Z',
  failureReason: "Detection didn't succeed after 3 attempts.",
  createdAt: '2026-01-01T09:00:00Z',
  artifacts: [],
};

const artifact = {
  id: '00000000-0000-0000-0000-0000000000r1',
  kind: 'overlay-video',
  sizeBytes: 2_000_000,
  createdAt: '2026-01-01T10:00:00Z',
  version: 3,
};

const completed = {
  ...failed,
  id: '00000000-0000-0000-0000-0000000000a2',
  videoFileName: 'final.mp4',
  stage: 'completed',
  failureReason: undefined,
  artifacts: [artifact],
};

test('an artifact receipt denial is announced in a different deletion dialog without replay', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const other = { ...completed, id: failed.id, videoFileName: 'other.mp4', artifacts: [{ ...artifact, id: 'other' }] };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed, other]) },
    { path: `/artifacts/${artifact.id}`, method: 'DELETE', failure: 'transport' },
    {
      path: /\/media-deletions\//,
      status: 403,
      body: {
        type: 'https://herberger.app/problems/forbidden',
        title: "You don't have access to this.",
        status: 403,
        detail:
          "Your account doesn't have administrator access. Ask Ada Admin, one of the club's administrators, if you need it.",
        contact: 'Ada Admin',
      },
    },
  ]);
  await act(async () => renderApp('/analyses'));
  fireEvent.click(screen.getByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = () => screen.getByRole('dialog', { name: 'Delete artifact' });
  await act(async () => fireEvent.click(within(dialog()).getByRole('button', { name: 'Delete artifact' })));
  const openOther = () => fireEvent.click(screen.getByRole('button', { name: 'Delete overlay video of other.mp4' }));
  openOther();
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  const context = /original deletion request.*Ask Ada Admin/;
  const feedback = expectModalDenial(dialog(), context);
  expect(feedback.getByText(context)).not.toHaveTextContent('final.mp4');
  const cancel = within(dialog()).getByRole('button', { name: 'Cancel' });
  expect(cancel).toHaveFocus();
  fireEvent.click(cancel);
  openOther();
  expect(dialog()).not.toHaveTextContent('Ask Ada Admin');
  expect(calls.filter(({ method }) => method === 'DELETE')).toHaveLength(1);
});

test('processing lists the stage, last change and failure reason of every request', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([failed, completed]) },
    { path: /^\/analyses\?stage=failed/, body: page([failed]) },
  ]);
  const user = userEvent.setup();
  await act(async () => renderApp('/analyses'));
  expect(screen.getByRole('heading', { level: 1, name: 'Processing status' })).toBeInTheDocument();
  expect(
    screen.getByText(/Staff Managers supervise the Staff Containers that perform detection and rendering\./),
  ).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: "Detection didn't succeed after 3 attempts." })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Failed' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Completed' })).toBeInTheDocument();
  expect(screen.getByRole('columnheader', { name: 'Artifacts' })).toBeVisible();
  expect(screen.getByRole('cell', { name: 'No artifacts' })).toBeVisible();

  await user.selectOptions(screen.getByLabelText('Show'), 'failed');
  await waitFor(() => expect(screen.queryByRole('cell', { name: 'final.mp4' })).not.toBeInTheDocument());
  expect(screen.getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  expect(calls.at(-1)?.path).toContain('stage=failed');
});

test('processing refreshes loaded pages in place and keeps the filter and keyboard focus', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const first = { ...failed, stage: 'detecting', failureReason: null };
  const second = { ...completed, stage: 'rendering' };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([first], 'second') },
    { path: /cursor=second/, body: page([second], 'third') },
  ];
  const calls = fakeApi(routes);
  await act(async () => {
    renderApp('/analyses');
  });
  const loadMore = screen.getByRole('button', { name: 'Load more' });
  loadMore.focus();
  await act(async () => {
    fireEvent.click(loadMore);
  });
  expect(screen.getByRole('cell', { name: 'Rendering' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Load more' })).toHaveFocus();

  routes.push(
    { path: /^\/analyses\?limit=50$/, body: page([failed], 'second') },
    { path: /cursor=second/, body: page([completed], 'third') },
  );
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(screen.getByRole('cell', { name: 'Detecting' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Rendering' })).toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(screen.getByRole('cell', { name: "Detection didn't succeed after 3 attempts." })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Completed' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Load more' })).toHaveFocus();

  routes.push({ path: /stage=detecting/, body: page([first]) });
  const filter = screen.getByLabelText('Show');
  filter.focus();
  await act(async () => {
    fireEvent.change(filter, { target: { value: 'detecting' } });
  });
  routes.push({ path: /stage=detecting/, body: page([]) });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(
    screen.getByText('Nothing is in this stage. Choose Everything under Show to view all stages.'),
  ).toBeInTheDocument();
  expect(filter).toHaveValue('detecting');
  expect(filter).toHaveFocus();
  expect(calls.at(-1)?.path).toContain('stage=detecting');
});

test('Processing announces a refresh failure assertively while keeping its loaded rows', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([failed]) },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/analyses'));
  const region = screen.getByRole('region', { name: 'Processing requests of the club' });
  const alert = region.querySelector('[aria-live="assertive"]');
  expect(alert).toBeEmptyDOMElement();
  routes.push({ path: '/analyses', status: 503 });
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1500));
  await tick();
  expect(alert).toHaveTextContent('Could not refresh this list. It will be checked again automatically.');
  expect(within(region).getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  routes.push({ path: '/analyses', body: page([completed]) });
  await tick();
  expect(alert).toBeEmptyDOMElement();
  expect(within(region).getByRole('cell', { name: 'final.mp4' })).toBeInTheDocument();
  expect(calls.filter(({ path }) => path.startsWith('/analyses?'))).toHaveLength(3);
});

test('Processing retains refresh guidance when opening a dialog and announces only new outages', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const healthy = { path: '/analyses', body: page([completed]) };
  const outage = { path: '/analyses', status: 503 };
  const routes: FakeRoute[] = [{ path: '/me', body: administrator }, healthy];
  fakeApi(routes);
  await act(async () => renderApp('/analyses'));
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1500));
  const message = /Processing requests of the club: Could not refresh this list/;
  routes.push(outage);
  await tick();
  const open = () => {
    fireEvent.click(screen.getByRole('button', { name: 'Delete overlay video of final.mp4' }));
    return screen.getByRole('dialog', { name: 'Delete artifact' });
  };
  const dialog = open();
  const cancel = within(dialog).getByRole('button', { name: 'Cancel' });
  const retained = expectModalFailure(dialog, message, false);
  await tick();
  expect(expectModalFailure(dialog, message, false)).toBe(retained);
  routes.push(healthy);
  await tick();
  expect(within(dialog).queryByText(message)).not.toBeInTheDocument();
  routes.push(outage);
  await tick();
  const fresh = expectModalFailure(dialog, message, true);
  await tick();
  expect(expectModalFailure(dialog, message, true)).toBe(fresh);
  expect(cancel).toHaveFocus();
  fireEvent.click(cancel);
  expectModalFailure(open(), message, false);
});

test.each([false, true])('analysis details names its artifacts (present: %s)', async (hasArtifacts) => {
  const path = `/analyses/${completed.id}`;
  fakeApi([
    { path: '/me', body: administrator },
    { path, body: { ...completed, artifacts: hasArtifacts ? [{ ...artifact, kind: 'detection-results' }] : [] } },
  ]);
  renderApp(path);
  expect(await screen.findByRole('heading', { name: 'Artifacts' })).toBeVisible();
  if (hasArtifacts) {
    const artifacts = screen.getByRole('list', { name: 'Artifacts' });
    expect(within(artifacts).getByRole('listitem')).toHaveTextContent('Detection results');
  } else {
    expect(screen.getByText('There are no artifacts for this analysis.')).toBeVisible();
  }
});

test('analysis details announces a newly failed stage assertively and routine stages politely', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const path = `/analyses/${failed.id}`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path, body: { ...failed, stage: 'detecting', failureReason: null } },
  ];
  fakeApi(routes);
  await act(async () => renderApp(path));
  const progress = screen.getByText('Detecting');
  expect(progress).toHaveAttribute('aria-live', 'polite');
  const alert = progress.parentElement?.querySelector('[aria-live="assertive"]');
  expect(alert).toBeEmptyDOMElement();
  routes.push({ path, body: failed });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(alert).toHaveTextContent('Failed');
  expect(progress).toBeEmptyDOMElement();
});

test.each([401, 403])('processing stops live refresh and clears all loaded pages after HTTP %i', async (status) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([failed], 'second') },
    { path: /cursor=second/, body: page([completed], 'third') },
  ];
  const calls = fakeApi(routes);
  await act(async () => {
    renderApp('/analyses');
  });
  const content = within(screen.getByRole('main'));
  const loadMore = content.getByRole('button', { name: 'Load more' });
  loadMore.focus();
  await act(async () => fireEvent.click(loadMore));

  routes.push({ path: /^\/analyses\?limit=50$/, status: 503, body: { title: 'Unavailable' } });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(content.getByText(/checked again automatically/)).toBeInTheDocument();
  expect(content.getByRole('cell', { name: failed.videoFileName })).toBeInTheDocument();
  expect(content.getByRole('cell', { name: completed.videoFileName })).toBeInTheDocument();

  routes.push(
    { path: /^\/analyses\?limit=50$/, body: page([failed], 'refreshed') },
    { path: /cursor=refreshed/, status, body: { title: 'Denied', contact: 'Ada Admin' } },
  );
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(content.getByRole('cell', { name: completed.videoFileName })).toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  const alert = content.getByRole('alert');
  expect(alert).toHaveFocus();
  if (status === 401) {
    expect(within(alert).getByRole('link', { name: 'Sign in again' })).toHaveAttribute('href', '/sign-in');
  } else {
    expect(alert).toHaveTextContent('Ask Ada Admin, one of the club’s administrators, if you need access.');
  }
  expect(content.queryByRole('table')).not.toBeInTheDocument();
  expect(content.queryByRole('button', { name: /Load more|Try again/ })).not.toBeInTheDocument();
  expect(content.queryByText(/checked again automatically/)).not.toBeInTheDocument();

  const before = calls.length;
  await act(async () => vi.advanceTimersByTimeAsync(6000));
  expect(calls).toHaveLength(before);
});

test('a denied live list refresh withdraws an open first-time deletion', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
  ];
  const calls = fakeApi(routes);
  await act(async () => renderApp('/analyses'));
  const opener = screen.getByRole('button', { name: 'Delete overlay video of final.mp4' });
  opener.focus();
  fireEvent.click(opener);
  const dialog = () => screen.queryByRole('dialog', { name: 'Delete artifact', hidden: true });

  routes.push({ path: '/analyses', status: 503 });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(dialog()).toHaveTextContent('final.mp4');

  routes.push({ path: '/analyses', status: 403 });
  await act(async () => vi.advanceTimersByTimeAsync(1500));
  expect(dialog()).not.toBeInTheDocument();
  expect(screen.queryByText(/final\.mp4/)).not.toBeInTheDocument();
  expect(within(screen.getByRole('main')).getByRole('alert')).toHaveTextContent('Ask one of the club’s administrators');
  expect(screen.getByRole('heading', { name: 'Processing status' })).toHaveFocus();
  expect(calls.filter(({ method }) => method === 'DELETE')).toHaveLength(0);
});

test('stalled initial and next pages can be retried without losing rows or focus', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const stalled = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/analyses', delay: stalled.promise, body: page([]) },
  ];
  fakeApi(routes);
  await act(async () => {
    renderApp('/analyses');
  });
  const content = within(screen.getByRole('main'));
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(content.getByRole('alert')).toHaveTextContent('Loading the list timed out. Try again.');
  routes.push(
    { path: '/analyses', body: page([failed], 'next') },
    { path: /cursor=next/, delay: stalled.promise, body: page([]) },
  );
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
  });
  const loadMore = screen.getByRole('button', { name: 'Load more' });
  loadMore.focus();
  await act(async () => {
    fireEvent.click(loadMore);
  });
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(content.getByRole('alert')).toHaveTextContent('Loading the list timed out. Try again.');
  expect(screen.getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  const retry = screen.getByRole('button', { name: 'Retry loading more' });
  expect(retry).toHaveFocus();

  routes.push({ path: /cursor=next/, body: page([completed], 'third') });
  await act(async () => {
    fireEvent.click(retry);
    stalled.resolve();
  });
  expect(screen.getByRole('cell', { name: 'final.mp4' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Load more' })).toHaveFocus();
});

test('deleting results needs confirmation and sends If-Match', async () => {
  const deletion = {
    id: '00000000-0000-4000-8000-000000000003',
    status: 'pending',
    totalObjects: 1,
    discovering: false,
    remainingObjects: 1,
  } as const;
  vi.spyOn(crypto, 'randomUUID').mockReturnValue(deletion.id);
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([{ ...completed, stage: 'rendering' }]) },
    { method: 'DELETE', path: `/artifacts/${artifact.id}`, status: 202, body: deletion },
    { path: `/media-deletions/${deletion.id}`, body: { ...deletion, status: 'completed', remainingObjects: 0 } },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  await user.click(await screen.findByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete artifact', hidden: true });
  expect(dialog).toHaveTextContent('Coaches lose access immediately.');
  expect(dialog).toHaveTextContent(/active analysis is withdrawn immediately and its jobs lose access to the Platform/);
  expect(dialog).toHaveTextContent('A remote Staff Container may still be running.');
  expect(dialog).toHaveTextContent("Only this artifact's stored file is removed in the background.");
  expect(dialog).toHaveTextContent("This can't be undone.");
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Delete artifact', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent(
    'Overlay video of final.mp4 was removed from coach access. Storage cleanup is queued.',
  );
  expect(screen.queryByRole('button', { name: 'Delete overlay video of final.mp4' })).not.toBeInTheDocument();
  expect(calls.find((c) => c.method === 'DELETE')?.headers['If-Match']).toBe('"3"');
  expect(
    await screen.findByText('Overlay video of final.mp4: storage cleanup complete.', {}, { timeout: 3000 }),
  ).toBeInTheDocument();
});

test('invalid saved artifact deletion entries announce unavailable progress without replaying work', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  sessionStorage.setItem(
    `herberger.management.operations.${administrator.id}`,
    JSON.stringify([
      { id: 'saved-deletion', label: 'Overlay video of final.mp4', kind: 'media', progress: { status: 'pending' } },
    ]),
  );
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
  ]);
  await act(async () => renderApp('/analyses'));
  const background = within(screen.getByRole('region', { name: 'Background operations' }));
  const warning = background.getByRole('alert');
  expect(warning).toHaveTextContent('This tab could not restore saved Background operations progress.');
  expect(warning).toHaveTextContent(/Processing.*Platform operator/);
  expect(warning).toHaveTextContent(/does not mean.*failed.*Do not resubmit/);
  expect(background.queryByText(/Overlay video of final\.mp4/)).not.toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(calls.some(({ method, path }) => method === 'DELETE' || path.startsWith('/media-deletions/'))).toBe(false);
});

test('a missing artifact deletion receipt enables a contextual retry', async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
    { method: 'DELETE', path: `/artifacts/${artifact.id}`, failure: 'transport' },
  ]);
  await act(async () => renderApp('/analyses'));
  fireEvent.click(screen.getByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = screen.getByRole('dialog', { name: 'Delete artifact', hidden: true });
  await act(async () => {
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete artifact', hidden: true }));
  });
  await act(async () => vi.advanceTimersByTimeAsync(5000));

  const retry = screen.getByRole('button', { name: 'Retry deletion overlay video of final.mp4' });
  expect(retry).toHaveTextContent('Retry deletion');
  expect(retry).toBeEnabled();
  expect(calls.filter(({ method }) => method === 'DELETE')).toHaveLength(1);
});

test.each([200, 403, 503])(
  'an artifact retry confirmation is retired when its receipt returns HTTP %i',
  async (status) => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    const id = '00000000-0000-4000-8000-000000000002';
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(id);
    const path = `/media-deletions/${id}`;
    const target = `/artifacts/${artifact.id}`;
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/analyses', body: page([completed]) },
      { method: 'DELETE', path: target, failure: 'transport' },
      { path, status: 404 },
    ];
    const calls = fakeApi(routes);
    await act(async () => renderApp('/analyses'));
    const dialogName = { name: 'Delete artifact', hidden: true };
    const dialog = () => within(screen.getByRole('dialog', dialogName));
    fireEvent.click(screen.getByRole('button', { name: 'Delete overlay video of final.mp4' }));
    await act(async () => fireEvent.click(dialog().getByRole('button', dialogName)));
    await act(async () => vi.advanceTimersByTimeAsync(5000));

    const retry = screen.getByRole('button', { name: 'Retry deletion overlay video of final.mp4' });
    retry.focus();
    fireEvent.click(retry);
    expect(dialog().getByRole('button', { name: 'Cancel', hidden: true })).toHaveFocus();

    routes.push({ path, status, body: { id, status: 'completed', totalObjects: 1, remainingObjects: 0 } });
    await act(async () => vi.advanceTimersByTimeAsync(5000));

    expect(screen.queryByRole('dialog', dialogName)).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Processing status' })).toHaveFocus();
    expect(calls.filter(({ method }) => method === 'DELETE').map(({ path }) => path)).toEqual([
      `${target}?operationId=${id}`,
    ]);
    const background = within(screen.getByRole('region', { name: 'Background operations' }));
    if (status === 200) {
      expect(background.getByText('Overlay video of final.mp4: Storage cleanup complete.')).toBeVisible();
    } else if (status === 503) {
      const feedback = /The original deletion is still unconfirmed\. This tab will keep checking automatically\./;
      expect(background.getByText(feedback)).toBeVisible();
      expect(screen.getByRole('alert')).toHaveTextContent(feedback);
      expect(screen.queryByRole('button', { name: /Retry deletion/ })).not.toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Delete overlay video of final.mp4' })).toBeDisabled();

      routes.push({ path, body: { id, status: 'completed', totalObjects: 1, remainingObjects: 0 } });
      await act(async () => vi.advanceTimersByTimeAsync(5000));
      expect(background.getByText('Overlay video of final.mp4: Storage cleanup complete.')).toBeVisible();
      expect(calls.filter(({ path: request }) => request.startsWith('/media-deletions/')).at(-1)?.path).toBe(path);
      expect(calls.filter(({ method }) => method === 'DELETE')).toHaveLength(1);
    } else {
      const guidance = background.getByRole('alert');
      expect(guidance).toHaveTextContent('Ask one of the club’s administrators');
      expect(guidance).not.toHaveTextContent('final.mp4');
    }
  },
);

test.each(['in place', 'after reload'])(
  'an artifact deletion receipt reconciles a stalled response %s',
  async (recovery) => {
    const response = deferred();
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: '/analyses', body: page([completed]) },
      { method: 'DELETE', path: `/artifacts/${artifact.id}`, status: 202, delay: response.promise },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    const started = renderApp('/analyses');
    await user.click(await screen.findByRole('button', { name: 'Delete overlay video of final.mp4' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete artifact', hidden: true });
    await user.click(within(dialog).getByRole('button', { name: 'Delete artifact', hidden: true }));
    const id = calls.find((call) => call.method === 'DELETE')?.path.split('operationId=')[1];
    expect(id).toBeTruthy();
    const path = `/media-deletions/${id}`;
    if (recovery === 'after reload') {
      started.unmount();
      renderApp('/analyses');
    } else {
      expect(within(dialog).getByRole('button', { name: /Deleting/, hidden: true })).toHaveAttribute(
        'aria-busy',
        'true',
      );
    }
    const background = within(await screen.findByRole('region', { name: 'Background operations' }));
    expect(background.getByText(/Checking whether the Platform accepted/)).toBeInTheDocument();
    await vi.waitFor(() => expect(calls.some((call) => call.path === path)).toBe(true), { timeout: 3000 });
    routes.push({ path, body: { id, status: 'retrying', discovering: false, totalObjects: 1, remainingObjects: 1 } });
    expect(await screen.findByText(/Retrying after a storage error/, {}, { timeout: 3000 })).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'Delete artifact', hidden: true })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete overlay video of final.mp4' })).not.toBeInTheDocument();
    expect(calls.filter((call) => call.method === 'GET' && call.path.startsWith('/analyses?')).length).toBeGreaterThan(
      1,
    );
    routes.push({ path, body: { id, status: 'completed', discovering: false, totalObjects: 1, remainingObjects: 0 } });
    expect(
      await screen.findByText('Overlay video of final.mp4: storage cleanup complete.', {}, { timeout: 3000 }),
    ).toBeInTheDocument();
    expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
  },
  8000,
);
