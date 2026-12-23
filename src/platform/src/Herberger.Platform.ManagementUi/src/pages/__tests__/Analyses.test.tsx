import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { formatDateTime } from '../../format';
import { administrator, fakeApi, page } from '../../test/fakeApi';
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
  expect(screen.getByText(/up to three attempts in total/i)).toBeInTheDocument();
  expect(await screen.findByRole('cell', { name: "Detection didn't succeed after 3 attempts." })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Failed' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Completed' })).toBeInTheDocument();

  await user.selectOptions(screen.getByLabelText('Show'), 'failed');
  await waitFor(() => expect(screen.queryByRole('cell', { name: 'final.mp4' })).not.toBeInTheDocument());
  expect(screen.getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  expect(calls.at(-1)?.path).toContain('stage=failed');
});

const withdrawn = { ...completed, stage: 'withdrawn', stageChangedAt: '2026-01-01T11:00:00Z', artifacts: [] };

test('deleting results needs confirmation and shows the latest stage and change time', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
    { method: 'DELETE', path: `/artifacts/${artifact.id}`, status: 204 },
    { path: `/analyses/${completed.id}`, body: withdrawn },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  await user.click(await screen.findByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete results', hidden: true });
  expect(dialog).toHaveTextContent("This can't be undone.");
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Delete results', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent(
    'The overlay video of final.mp4 is no longer available. Storage cleanup is queued.',
  );
  expect(screen.queryByRole('button', { name: 'Delete overlay video of final.mp4' })).not.toBeInTheDocument();
  const row = within(screen.getByRole('row', { name: /final\.mp4/ }));
  expect(row.getByRole('cell', { name: 'Withdrawn' })).toBeInTheDocument();
  expect(row.getByRole('cell', { name: formatDateTime(withdrawn.stageChangedAt) })).toBeInTheDocument();
  expect(calls.find((c) => c.method === 'DELETE')?.headers['If-Match']).toBe('"3"');
});

test('deleting results removes the withdrawn analysis from the Completed view', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
    { path: /^\/analyses\?stage=completed/, body: page([completed]) },
    { method: 'DELETE', path: `/artifacts/${artifact.id}`, status: 204 },
    { path: `/analyses/${completed.id}`, body: withdrawn },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  await user.selectOptions(await screen.findByLabelText('Show'), 'completed');
  await user.click(await screen.findByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = within(screen.getByRole('dialog', { name: 'Delete results', hidden: true }));
  await user.click(dialog.getByRole('button', { name: 'Delete results', hidden: true }));

  expect(await screen.findByText('Nothing is in this stage.')).toBeInTheDocument();
  expect(screen.getByLabelText('Show')).toHaveValue('completed');
  expect(screen.queryByRole('row', { name: /final\.mp4/ })).not.toBeInTheDocument();
});
