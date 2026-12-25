import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { deferred, fakeApi, page, type FakeRoute } from '../test/fakeApi';
import { DataTable } from './DataTable';
import { usePagedList } from './usePagedList';

afterEach(() => vi.unstubAllGlobals());

function Table({ path = '/items' }: { path?: string }) {
  const list = usePagedList<string>(path);
  return (
    <>
      <button type="button" onClick={list.reload}>
        Reload
      </button>
      <button
        type="button"
        onClick={() => {
          list.loadMore();
          list.loadMore();
        }}
      >
        Request twice
      </button>
      <DataTable
        caption="Items"
        columns={[{ header: 'Name', cell: (item) => item }]}
        empty="No items"
        list={list}
        rowKey={(item) => item}
      />
    </>
  );
}

test.each(['reload', 'filter'])('pending pages cannot duplicate or reappear after a %s', async (change) => {
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: '/items', body: page(['Original'], 'next') },
    { path: /cursor=next$/, body: page(['Stale']), delay: pending.promise },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  const { rerender } = render(<Table />);
  await screen.findByText('Original');
  await user.click(screen.getByRole('button', { name: 'Request twice' }));
  expect(calls.filter((call) => call.path.includes('cursor=next'))).toHaveLength(1);
  routes.push({ path: /limit=50$/, body: page(['Fresh']) });
  if (change === 'filter') {
    rerender(<Table path="/items?status=other" />);
  } else {
    await user.click(screen.getByRole('button', { name: 'Reload' }));
  }
  await screen.findByText('Fresh');
  await act(async () => pending.resolve());
  expect(screen.queryByText('Stale')).not.toBeInTheDocument();
});

test('a failed next page announces the error and can be retried without losing the first page', async () => {
  const routes: FakeRoute[] = [
    { path: '/items', body: page(['First'], 'next') },
    { path: /cursor=next$/, status: 503, body: { title: 'Wait a moment and try again.' } },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  render(<Table />);
  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Wait a moment and try again.');
  expect(screen.getByText('First')).toBeInTheDocument();
  routes.push({ path: /cursor=next$/, body: page(['Second']) });
  await user.click(screen.getByRole('button', { name: 'Retry loading more' }));
  expect(await screen.findByText('Second')).toBeInTheDocument();
  expect(screen.getByText('First')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});
