import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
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
  expect(screen.getByText(/Staff Managers claim jobs and Staff Containers do the work\./)).toBeVisible();
  expect(await screen.findByRole('cell', { name: "Detection didn't succeed after 3 attempts." })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Failed' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Completed' })).toBeInTheDocument();
  const completedRow = screen.getByRole('row', { name: /final\.mp4/ });
  expect(within(completedRow).getByRole('time')).toHaveAttribute('datetime', completed.stageChangedAt);
  expect(within(completedRow).getByText(/Overlay video \(2 MB\)/)).toBeInTheDocument();

  await user.selectOptions(screen.getByLabelText('Show'), 'failed');
  await waitFor(() => expect(screen.queryByRole('cell', { name: 'final.mp4' })).not.toBeInTheDocument());
  expect(screen.getByRole('cell', { name: 'derby.mp4' })).toBeInTheDocument();
  expect(calls.at(-1)?.path).toContain('stage=failed');
});

test('deleting results needs confirmation and tracks storage cleanup', async () => {
  const cleanup = { id: 'cleanup', status: 'pending', discovering: true, totalObjects: 0, remainingObjects: 0 };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([completed]) },
    { method: 'DELETE', path: `/artifacts/${artifact.id}`, status: 202, body: cleanup },
    {
      path: '/media-deletions/cleanup',
      body: { ...cleanup, status: 'completed', discovering: false, totalObjects: 1 },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/analyses');
  await user.click(await screen.findByRole('button', { name: 'Delete overlay video of final.mp4' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete results', hidden: true });
  expect(dialog).toHaveTextContent("This can't be undone.");
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Delete results', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent('Overlay video of final.mp4 is hidden from coaches.');
  expect(await screen.findByText(/Storage cleanup is complete\./)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Delete overlay video of final.mp4' })).not.toBeInTheDocument();
  expect(calls.find((c) => c.method === 'DELETE')?.headers['If-Match']).toBe('"3"');
});
