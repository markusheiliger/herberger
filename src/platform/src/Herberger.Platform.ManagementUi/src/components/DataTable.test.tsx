import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { fakeApi, page, type FakeRoute } from '../test/fakeApi';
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
        empty="Nothing here."
      />
    </>
  );
}

test('an unreadable first page can be retried instead of showing an empty list', async () => {
  vi.stubGlobal(
    'fetch',
    vi
      .fn()
      .mockResolvedValueOnce(new Response('<html>not JSON</html>'))
      .mockResolvedValueOnce(Response.json(page(['Recovered']))),
  );
  render(<List />);
  expect(await screen.findByRole('alert')).toHaveTextContent('The list could not be read.');
  expect(screen.queryByText('Nothing here.')).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByText('Recovered')).toBeInTheDocument();
});

test('an invalid next page preserves existing rows and retries the same cursor', async () => {
  const routes: FakeRoute[] = [
    { path: /^\/items\?limit=50$/, body: page(['First'], 'next') },
    { path: /cursor=next/, body: { items: null } },
  ];
  const calls = fakeApi(routes);
  render(<List />);
  fireEvent.click(await screen.findByRole('button', { name: 'Load more' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('The list could not be read.');
  expect(screen.getByText('First')).toBeInTheDocument();

  routes.push({ path: /cursor=next/, body: page(['Second']) });
  fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByText('Second')).toBeInTheDocument();
  expect(calls.filter(({ path }) => path.includes('cursor=next'))).toHaveLength(2);
});

test.each(['filter', 'reload'])('load more is not duplicated and cannot overwrite a %s', async (change) => {
  let release: () => void = () => undefined;
  const delay = new Promise<void>((resolve) => {
    release = resolve;
  });
  const routes: FakeRoute[] = [
    { path: /^\/items\?limit=50$/, body: page(['First'], 'next') },
    { path: /cursor=next/, body: page(['Stale']), delay },
  ];
  const calls = fakeApi(routes);
  const { rerender } = render(<List />);
  const more = await screen.findByRole('button', { name: 'Load more' });
  act(() => {
    fireEvent.click(more);
    fireEvent.click(more);
  });
  expect(more).toBeDisabled();
  expect(calls.filter(({ path }) => path.includes('cursor=next'))).toHaveLength(1);

  if (change === 'filter') {
    routes.push({ path: /filter=active/, body: page(['Current']) });
    rerender(<List path="/items?filter=active" />);
  } else {
    routes.push({ path: /^\/items\?limit=50$/, body: page(['Current']) });
    fireEvent.click(screen.getByRole('button', { name: 'Reload' }));
  }
  expect(await screen.findByText('Current')).toBeInTheDocument();
  await act(async () => release());
  expect(screen.getByText('Current')).toBeInTheDocument();
  expect(screen.queryByText('Stale')).not.toBeInTheDocument();
});
