import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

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

test('processing lists the stage, last change and failure reason of every request', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([failed, completed]) },
    { path: /^\/analyses\?stage=failed/, body: page([failed]) },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  expect(await screen.findByRole('heading', { level: 1, name: 'Processing status' })).toBeInTheDocument();
  expect(await screen.findByRole('cell', { name: "Detection didn't succeed after 3 attempts." })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Failed' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Completed' })).toBeInTheDocument();

  await user.selectOptions(screen.getByLabelText('Show'), 'failed');
  await waitFor(() => expect(screen.queryByRole('cell', { name: 'final.mp4' })).not.toBeInTheDocument());
  expect(screen.getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  expect(calls.at(-1)?.path).toContain('stage=failed');
});

test('an empty processing filter updates the existing live status without moving focus', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
    { path: /^\/analyses\?stage=failed&/, body: page([]) },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  const status = await screen.findByText('1 shown');
  const filter = screen.getByLabelText('Show');
  await user.selectOptions(filter, 'failed');
  expect(await screen.findByText('Nothing is in this stage.')).toBe(status);
  expect(status).toHaveAttribute('aria-live', 'polite');
  expect(filter).toHaveFocus();
});

test.each([
  { read: 'first page', path: /^\/analyses\?limit=50$/, retry: 'Try again', result: '1 shown' },
  { read: 'next page', path: /^\/analyses\?.*&cursor=next$/, retry: 'Retry next page', result: '2 shown' },
])('a $read failure is announced once and can be retried', async ({ read, path, retry, result }) => {
  const message = 'Processing requests could not be loaded. Try again.';
  const nextPage = read === 'next page';
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed], 'next') },
    { path, status: 503, body: { title: 'Unavailable', status: 503, detail: message } },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/analyses');
  if (nextPage) {
    await user.click(await screen.findByRole('button', { name: 'Load more' }));
  }

  const alert = await screen.findByText(message);
  expect(alert).toHaveRole('alert');
  if (nextPage) {
    expect(screen.getByText('final.mp4')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: retry })).toHaveFocus();
    expect(screen.queryByText('1 shown')).not.toBeInTheDocument();
  }

  routes.push({ path, body: nextPage ? page([failed]) : page([completed]) });
  await user.click(screen.getByRole('button', { name: retry }));
  const status = await screen.findByText(result);
  expect(status).toHaveAttribute('aria-live', 'polite');
  expect(status).toHaveFocus();
  expect(alert).not.toBeInTheDocument();
  expect(calls.filter((call) => path.test(call.path))).toHaveLength(2);
});

test('deleting results needs confirmation and sends If-Match', async () => {
  const receipt = '/media-deletions/00000000-0000-0000-0000-000000000001';
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
    {
      method: 'DELETE',
      path: `/artifacts/${artifact.id}`,
      status: 202,
      headers: { Location: `/api/management/v1${receipt}` },
    },
    { path: receipt, body: { status: 'completed', discovering: false, totalObjects: 1, remainingObjects: 0 } },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  await user.click(await screen.findByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete results', hidden: true });
  expect(dialog).toHaveTextContent("This can't be undone.");
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Delete results', hidden: true }));

  expect(
    await screen.findByText('Overlay video of final.mp4 is hidden. Storage cleanup is tracked below.'),
  ).toBeInTheDocument();
  expect(await screen.findByText('Overlay video of final.mp4: Storage cleanup complete.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Delete overlay video of final.mp4' })).not.toBeInTheDocument();
  expect(calls.find((c) => c.method === 'DELETE')?.headers['If-Match']).toBe('"3"');
});
