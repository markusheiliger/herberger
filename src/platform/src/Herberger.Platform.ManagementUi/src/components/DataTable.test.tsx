import { act, fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { afterEach, expect, test, vi } from 'vitest';
import { useState } from 'react';
import { SessionProvider } from '../session';
import {
  administrator,
  deferred,
  fakeApi,
  page,
  unexpectedMessage,
  unexpectedProblem,
  type FakeRoute,
} from '../test/fakeApi';
import { expectModalDenial } from '../test/renderApp';
import { DataTable } from './DataTable';
import { Dialog } from './Dialog';
import { NoticeProvider } from './Notices';
import { usePagedList } from './usePagedList';

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const itemKey = (item: string) => item;

function Table({ path = '/items', live = false }: { path?: string; live?: boolean }) {
  const list = usePagedList<string>(path, live ? { key: itemKey, live } : undefined);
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
        columns={[{ header: 'Name', cell: (item) => <button type="button">{item}</button> }]}
        empty="No items"
        list={list}
        rowKey={itemKey}
      />
    </>
  );
}

test('a failed list explains the problem and the next action without diagnostics', async () => {
  fakeApi([{ path: '/items', status: 500, body: unexpectedProblem }]);
  render(<Table />);
  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent(unexpectedMessage);
  expect(alert).not.toHaveTextContent(unexpectedProblem.traceId);
});

test.each(['reload', 'filter', 'filter during reload'])(
  'pending pages cannot duplicate or reappear after a %s',
  async (change) => {
    const pending = deferred();
    const reloading = deferred();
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
    routes.push({ path: '/items', body: page(['Fresh']), delay: reloading.promise });
    if (change !== 'filter') {
      await user.click(screen.getByRole('button', { name: 'Reload' }));
    }
    if (change !== 'reload') {
      routes.push({ path: '/items?status=other&limit=50', body: page(['Filtered']) });
      rerender(<Table path="/items?status=other" />);
      await screen.findByText('Filtered');
    }
    await act(async () => {
      pending.resolve();
      reloading.resolve();
    });
    if (change === 'reload') {
      expect(screen.getByText('Fresh')).toBeInTheDocument();
      expect(screen.getByText('0 more items loaded. 1 shown. No more items.')).toBeVisible();
    } else {
      expect(screen.getByText('Filtered')).toBeInTheDocument();
      expect(screen.queryByText('Fresh')).not.toBeInTheDocument();
      expect(screen.queryByText(/more items? loaded/)).not.toBeInTheDocument();
    }
    expect(screen.queryByText('Stale')).not.toBeInTheDocument();
  },
);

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

test.each([401, 403])(
  'a denied next page (%i) clears the table and gives the keyboard a denial target',
  async (status) => {
    const pending = deferred();
    const calls = fakeApi([
      { path: '/items', body: page(['First'], 'next') },
      { path: /cursor=next$/, status, body: { title: 'Denied', contact: 'Ada Admin' }, delay: pending.promise },
    ]);
    const user = userEvent.setup();
    render(
      <MemoryRouter>
        <Table />
      </MemoryRouter>,
    );
    await user.click(await screen.findByRole('button', { name: 'Load more' }));
    expect(screen.getByRole('button', { name: 'Loading…' })).toHaveFocus();
    await act(async () => pending.resolve());
    const alert = screen.getByRole('alert');
    expect(alert).toHaveFocus();
    if (status === 401) {
      expect(screen.getByRole('link', { name: 'Sign in again' })).toHaveAttribute('href', '/sign-in');
    } else {
      expect(alert).toHaveTextContent('Ask Ada Admin, one of the club’s administrators');
    }
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /try again|retry|load more/i })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Request twice' }));
    expect(calls.filter((call) => call.path.includes('cursor=next'))).toHaveLength(1);
  },
);

test('a fresh list denial gives the open dialog keyboard access to sign-in without replaying on reopen', async () => {
  const pending = deferred();
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/items', status: 401, delay: pending.promise },
  ]);
  function Page() {
    const [open, setOpen] = useState(false);
    return (
      <>
        <button type="button" onClick={() => setOpen(true)}>
          Open details
        </button>
        <Dialog title="Details" open={open} onClose={() => setOpen(false)}>
          <button type="button" data-initial-focus onClick={() => setOpen(false)}>
            Close
          </button>
        </Dialog>
        <Table />
      </>
    );
  }
  const user = userEvent.setup();
  render(
    <MemoryRouter>
      <SessionProvider>
        <NoticeProvider>
          <Page />
        </NoticeProvider>
      </SessionProvider>
    </MemoryRouter>,
  );
  const opener = screen.getByRole('button', { name: 'Open details' });
  await user.click(opener);
  const dialog = () => screen.getByRole('dialog', { name: 'Details' });
  const close = within(dialog()).getByRole('button', { name: 'Close' });
  await act(async () => pending.resolve());
  const feedback = expectModalDenial(dialog(), /^Your session is no longer valid\./);
  expect(close).toHaveFocus();
  await user.tab();
  const signIn = feedback.getByRole('link', { name: 'Sign in again' });
  expect(signIn).toHaveFocus();
  expect(signIn).toHaveAttribute('href', '/sign-in');
  await user.click(close);
  expect(screen.getByText(/to view this list/, { selector: 'p' })).toHaveAttribute('role', 'alert');
  await user.click(opener);
  expect(within(dialog()).queryByRole('link', { name: 'Sign in again' })).not.toBeInTheDocument();
  expect(calls.filter(({ path }) => path.startsWith('/items'))).toHaveLength(1);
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
  const other = screen.getByRole('button', { name: 'First' });
  expect(other).toHaveFocus();
  await act(async () => pending.resolve());
  expect(screen.getByRole('row', { name: 'Second' })).toBeInTheDocument();
  expect(other).toHaveFocus();
});

async function refreshTick() {
  await act(async () => vi.advanceTimersByTimeAsync(1500));
}

test.each([401, 403])('a live list clears its rows and stops polling when an HTTP %i body stalls', async (status) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const pending = deferred();
  const routes: FakeRoute[] = [{ path: '/items', body: page(['Stale row']) }];
  const calls = fakeApi(routes);
  await act(async () =>
    render(
      <MemoryRouter>
        <Table live />
      </MemoryRouter>,
    ),
  );
  routes.push({ path: '/items', status, body: { title: 'Denied' }, bodyDelay: pending.promise });
  await refreshTick();
  expect(calls).toHaveLength(2);
  expect(screen.getByText('Stale row')).toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(screen.getByRole('alert')).toHaveTextContent(
    status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators',
  );
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /try again|retry/i })).not.toBeInTheDocument();
  await act(async () => pending.resolve());
  await act(async () => vi.advanceTimersByTimeAsync(15_000));
  expect(calls).toHaveLength(2);
});

test('live paging reconciles entering and leaving rows using fresh boundaries and keeps surviving focus', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: /limit=50$/, body: page(['B', 'C'], 'C') },
    { path: /cursor=C$/, body: page(['D', 'E'], 'E') },
    { path: /cursor=E$/, body: page(['F']) },
  ];
  const calls = fakeApi(routes);
  await act(async () => render(<Table live />));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Load more' })));
  const surviving = screen.getByRole('button', { name: 'D' });
  surviving.focus();

  routes.push({ path: /limit=50$/, body: page(['A', 'B'], 'B') }, { path: /cursor=B$/, body: page(['C', 'D'], 'D') });
  await refreshTick();
  expect(calls.at(-1)?.path).toBe('/items?limit=50');
  expect(screen.queryByRole('button', { name: 'A' })).not.toBeInTheDocument();
  await refreshTick();
  expect(calls.at(-1)?.path).toBe('/items?limit=50&cursor=B');
  expect(screen.getAllByRole('row').slice(1)).toHaveLength(4);
  expect(screen.getByRole('button', { name: 'C' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'E' })).not.toBeInTheDocument();
  expect(surviving).toHaveFocus();

  routes.push({ path: /cursor=D$/, status: 503, body: { title: 'Wait a moment and try again.' } });
  const more = screen.getByRole('button', { name: 'Load more' });
  more.focus();
  await act(async () => fireEvent.click(more));
  expect(calls.at(-1)?.path).toBe('/items?limit=50&cursor=D');
  expect(screen.getByRole('button', { name: 'Retry loading more' })).toHaveFocus();

  routes.push({ path: /limit=50$/, body: page(['B', 'C'], 'C') }, { path: /cursor=C$/, body: page(['D', 'F']) });
  await refreshTick();
  await refreshTick();
  expect(screen.getByRole('button', { name: 'F' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'A' })).not.toBeInTheDocument();
  expect(more).not.toBeInTheDocument();
  expect(screen.getByText('Items')).toHaveFocus();
  expect(screen.queryByText(/more items? loaded/)).not.toBeInTheDocument();
});

test('an append supersedes an overlapping poll and announces only newly displayed final rows', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const pending = deferred();
  const routes: FakeRoute[] = [
    { path: /limit=50$/, body: page(['First'], 'next') },
    { path: /cursor=next$/, body: page(['First', 'Second']) },
  ];
  const calls = fakeApi(routes);
  await act(async () => render(<Table live />));
  routes.push({ path: /limit=50$/, body: page(['Stale']), delay: pending.promise });
  await refreshTick();
  const more = screen.getByRole('button', { name: 'Load more' });
  more.focus();
  await act(async () => fireEvent.click(more));
  await act(async () => pending.resolve());
  expect(calls.filter((call) => call.path.includes('cursor=next'))).toHaveLength(1);
  expect(screen.queryByText('Stale')).not.toBeInTheDocument();
  expect(screen.getByRole('row', { name: 'First' })).toBeInTheDocument();
  expect(screen.getByRole('row', { name: 'Second' })).toHaveFocus();
  expect(screen.getByText('1 more item loaded. 2 shown. No more items.')).toHaveAttribute('aria-live', 'polite');
});
