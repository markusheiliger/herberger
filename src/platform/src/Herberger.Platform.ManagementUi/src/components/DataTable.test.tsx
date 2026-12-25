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
  expect(screen.getByText('1 more item loaded. 2 shown. No more items.')).toHaveAttribute('aria-live', 'polite');
});

test('keyboard paging announces progress and moves focus only after the final page', async () => {
  fakeApi([
    { path: '/items', body: page(['First'], 'next') },
    { path: /cursor=next$/, body: page(['Second'], 'last') },
    { path: /cursor=last$/, body: page(['Third', 'Fourth']) },
  ]);
  const user = userEvent.setup();
  render(<Table />);
  const more = await screen.findByRole('button', { name: 'Load more' });
  await user.tab();
  await user.tab();
  await user.tab();
  expect(more).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByText('1 more item loaded. 2 shown.')).toHaveAttribute('aria-live', 'polite');
  expect(more).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByText('2 more items loaded. 4 shown. No more items.')).toHaveAttribute(
    'aria-live',
    'polite',
  );
  expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
  expect(screen.getByRole('row', { name: 'Third' })).toHaveFocus();
});

test('a final page does not steal focus if the user moved away while waiting', async () => {
  const pending = deferred();
  fakeApi([
    { path: '/items', body: page(['First'], 'next') },
    { path: /cursor=next$/, body: page(['Second']), delay: pending.promise },
  ]);
  const user = userEvent.setup();
  render(<Table />);
  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  await user.tab({ shift: true });
  const other = screen.getByRole('button', { name: 'Request twice' });
  expect(other).toHaveFocus();
  await act(async () => pending.resolve());
  expect(screen.getByRole('row', { name: 'Second' })).toBeInTheDocument();
  expect(other).toHaveFocus();
});
