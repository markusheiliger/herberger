import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { fakeApi, page } from '../test/fakeApi';
import { DataTable } from './DataTable';
import { usePagedList } from './usePagedList';

afterEach(() => vi.unstubAllGlobals());

function List({ path = '/items' }: { path?: string }) {
  const list = usePagedList<string>(path);
  return (
    <>
      <button type="button" onClick={list.reload}>
        Reload
      </button>
      <DataTable
        caption="Items"
        columns={[{ header: 'Name', cell: (item) => item }]}
        list={list}
        rowKey={(item) => item}
        empty="No items"
      />
    </>
  );
}

test('invalid JSON on the first page shows a safe error and can be retried', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('<p>Unexpected HTML</p>')));
  const user = userEvent.setup();
  render(<List />);

  const error = await screen.findByRole('alert');
  expect(error).toHaveTextContent(/could not be read.*try again/i);
  expect(error).not.toHaveTextContent('Unexpected HTML');
  expect(screen.queryByText('No items')).not.toBeInTheDocument();

  fakeApi([{ path: '/items', body: page(['Recovered row']) }]);
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('cell', { name: 'Recovered row' })).toBeInTheDocument();
});

test('a malformed next page preserves the current rows and retries the same cursor', async () => {
  const routes = [
    { path: '/items', body: page(['First row'], 'next') },
    { path: /cursor=next/, body: { items: ['Broken row'], nextCursor: 42 } },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  render(<List />);

  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  expect(await screen.findByRole('alert')).toHaveTextContent(/could not be read.*try again/i);
  expect(screen.getByRole('cell', { name: 'First row' })).toBeInTheDocument();
  expect(screen.queryByRole('cell', { name: 'Broken row' })).not.toBeInTheDocument();

  const calls = fakeApi([{ path: /cursor=next/, body: page(['Second row']) }]);
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('cell', { name: 'Second row' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'First row' })).toBeInTheDocument();
  expect(calls.map((call) => call.path)).toEqual(['/items?limit=50&cursor=next']);
});

test.each([
  { change: 'filter', status: 200, body: page(['Stale row'], 'stale') },
  { change: 'reload', status: 500, body: { title: 'Stale failure', status: 500 } },
])('a stale Load more response cannot change the list after $change', async ({ change, status, body }) => {
  let finishOldPage: (() => void) | undefined;
  const delay = new Promise<void>((resolve) => {
    finishOldPage = resolve;
  });
  const calls = fakeApi([
    { path: '/items', body: page(['Original row'], 'old') },
    { path: /cursor=old/, status, body, delay },
  ]);
  const user = userEvent.setup();
  const view = render(<List />);

  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  expect(screen.getByRole('button', { name: 'Loading…' })).toBeInTheDocument();
  expect(calls.at(-1)?.path).toContain('cursor=old');

  let finishNewPage: (() => void) | undefined;
  const newDelay = new Promise<void>((resolve) => {
    finishNewPage = resolve;
  });
  const newCalls = fakeApi([
    { path: '/items', body: page(['Current row'], 'current') },
    { path: /cursor=current/, body: page(['Current second row']), delay: newDelay },
  ]);
  if (change === 'filter') {
    view.rerender(<List path="/items?status=sent" />);
  } else {
    await user.click(screen.getByRole('button', { name: 'Reload' }));
  }
  expect(await screen.findByRole('cell', { name: 'Current row' })).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Load more' }));
  await act(async () => finishOldPage?.());
  expect(screen.queryByRole('cell', { name: 'Stale row' })).not.toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Loading…' })).toBeDisabled();

  await act(async () => finishNewPage?.());
  expect(await screen.findByRole('cell', { name: 'Current second row' })).toBeInTheDocument();
  expect(newCalls.at(-1)?.path).toContain('cursor=current');
  expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
});
