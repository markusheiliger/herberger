import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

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

test('videos list their match, team, status and size', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([]) },
    { path: '/videos', body: page([video]) },
  ]);
  renderApp('/media');
  expect(await screen.findByRole('cell', { name: 'game.mkv' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Home game' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Accepted' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: /^1[.,]5 GB$/ })).toBeInTheDocument();
});

test('deleting a video needs confirmation and sends If-Match', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([]) },
    { path: '/videos', body: page([video]) },
    { method: 'DELETE', path: `/videos/${video.id}`, status: 202, body: { id: 'deletion-id', complete: false } },
  ]);
  const user = userEvent.setup();
  renderApp('/media');
  await user.click(await screen.findByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete video', hidden: true });
  expect(dialog).toHaveTextContent("This can't be undone.");
  expect(calls.some((c) => c.method === 'DELETE')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Delete video', hidden: true }));

  expect(await screen.findByText('game.mkv is hidden. Storage removal is queued.')).toBeInTheDocument();
  expect(screen.queryByRole('cell', { name: 'game.mkv' })).not.toBeInTheDocument();
  expect(calls.find((c) => c.method === 'DELETE')?.headers['If-Match']).toBe('"4"');
});

test('a stale video shows the conflict and reloads the list', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([]) },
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

test('a queued video deletion hides the row but waits for storage confirmation', async () => {
  const deletion = { id: 'deletion-id', complete: false };
  const routes = [
    { path: '/me', body: administrator },
    { path: '/analyses', body: page([]) },
    { path: '/videos', body: page([video]) },
    { method: 'DELETE', path: `/videos/${video.id}`, status: 202, body: deletion },
    { path: `/media-deletions/${deletion.id}`, body: deletion },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/media');
  await user.click(await screen.findByRole('button', { name: 'Delete video game.mkv of Home game' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete video', hidden: true });
  await user.click(within(dialog).getByRole('button', { name: 'Delete video', hidden: true }));

  expect(await screen.findByText('game.mkv is hidden. Storage removal is queued.')).toBeInTheDocument();
  expect(screen.queryByRole('cell', { name: 'game.mkv' })).not.toBeInTheDocument();
  await vi.waitFor(() => expect(calls.some((call) => call.path === `/media-deletions/${deletion.id}`)).toBe(true), {
    timeout: 3000,
  });
  expect(screen.getByRole('status')).not.toHaveTextContent('game.mkv is deleted.');
  deletion.complete = true;
  await screen.findByText('game.mkv is deleted.', {}, { timeout: 3000 });
});
