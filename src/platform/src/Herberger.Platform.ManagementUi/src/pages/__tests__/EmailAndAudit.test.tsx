import { act, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

const failed = {
  id: '00000000-0000-0000-0000-0000000000e1',
  template: 'invitation',
  recipient: 'new@example.org',
  status: 'failed',
  attemptCount: 4,
  lastError: 'Delivery uncertain',
  createdAt: '2026-01-01T10:00:00Z',
};

test.each(['first page', 'next page', 'retried first page'])(
  'a superseded %s reports its own result without replacing the current filter',
  async (request) => {
    const held = deferred();
    const sent = { ...failed, recipient: 'sent@example.org', status: 'sent' };
    const queued = { ...failed, recipient: 'queued@example.org', status: 'queued' };
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { path: /status=failed/, body: page([failed], 'next') },
      { path: /status=sent/, body: page([sent]) },
      { path: /status=queued/, body: page([queued]), delay: held.promise },
      {
        path: /status=failed.*cursor=next/,
        status: 503,
        body: { title: 'Unavailable', status: 503, detail: 'Try loading the next page again.' },
        delay: held.promise,
      },
    ];
    if (request === 'retried first page') {
      routes.push({ path: /status=queued/, status: 503, body: { title: 'List unavailable', status: 503 } });
    }
    fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/email-deliveries');
    await screen.findByText(failed.recipient);
    const filter = screen.getByLabelText('Show');
    if (request === 'next page') {
      await user.click(screen.getByRole('button', { name: 'Load more' }));
    } else {
      await user.selectOptions(filter, 'queued');
      if (request === 'retried first page') {
        routes.pop();
        await user.click(await screen.findByRole('button', { name: 'Try again' }));
      }
    }
    expect(screen.getByRole('table').parentElement).toHaveAttribute('aria-busy', 'true');
    await user.selectOptions(filter, 'sent');
    await screen.findByText(sent.recipient);
    held.resolve();
    if (request === 'next page') {
      expect(
        await screen.findByText('Load more failed email deliveries: Try loading the next page again.'),
      ).toBeVisible();
    } else {
      const operation = request === 'first page' ? 'Load' : 'Retry loading';
      expect(await screen.findByText(`${operation} queued email deliveries: 1 entries loaded.`)).toBeVisible();
    }
    expect(screen.queryByText(queued.recipient)).not.toBeInTheDocument();
    expect(screen.getByText(sent.recipient)).toBeVisible();
  },
);

test('failed deliveries are listed by default and can be retried', async () => {
  let queued = false;
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', reply: () => page(queued ? [] : [failed]) },
    {
      method: 'POST',
      path: `/email-deliveries/${failed.id}/retry`,
      status: 202,
      reply: () => {
        queued = true;
      },
    },
    { path: new RegExp(`/email-deliveries/${failed.id}/retries/[0-9a-f-]{36}$`), body: { status: 'sent' } },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  expect(await screen.findByText('Delivery uncertain')).toBeInTheDocument();
  expect(screen.getByText(/Check with the recipient before retrying/)).toBeVisible();
  expect(calls[1]?.path).toContain('status=failed');
  await user.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByRole('status')).toHaveTextContent('The email to new@example.org is queued again.');
  await user.click(screen.getByRole('button', { name: 'Check retry status' }));
  const completed = await screen.findByText('new@example.org: Sent');
  expect(completed).toHaveFocus();
  const submitted = calls.find(({ method }) => method === 'POST');
  const operationId = submitted?.path.split('operationId=')[1];
  expect(operationId).toMatch(/^[0-9a-f-]{36}$/);
  expect(calls.some(({ path }) => path === `/email-deliveries/${failed.id}/retries/${operationId}`)).toBe(true);
});

test('co-settling superseded pages report each result without replacing the sent list', async () => {
  const held = deferred();
  const sent = { ...failed, recipient: 'sent@example.org', status: 'sent' };
  const queued = { ...failed, recipient: 'queued@example.org', status: 'queued' };
  fakeApi([
    { path: '/me', body: administrator },
    { path: /status=failed/, body: page([failed], 'next') },
    { path: /cursor=next/, status: 503, body: { title: 'Try the next page again.' }, delay: held.promise },
    { path: /status=queued/, body: page([queued]), delay: held.promise },
    { path: /^\/email-deliveries\?limit=/, body: page([failed, queued]), delay: held.promise },
    { path: /status=sent/, body: page([sent]) },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  const filter = screen.getByLabelText('Show');
  await user.selectOptions(filter, 'queued');
  await user.selectOptions(filter, '');
  await user.selectOptions(filter, 'sent');
  await screen.findByText(sent.recipient);

  await act(async () => held.resolve());
  const status = screen.getByRole('status');
  expect(status).toHaveTextContent('Load queued email deliveries: 1 entries loaded.');
  expect(status).toHaveTextContent('Load all email deliveries: 2 entries loaded.');
  expect(screen.getByRole('alert')).toHaveTextContent('Load more failed email deliveries: Try the next page again.');
  expect(screen.getByRole('table')).toHaveTextContent(sent.recipient);
  expect(screen.getByRole('table')).not.toHaveTextContent(failed.recipient);
  expect(screen.getByRole('table')).not.toHaveTextContent(queued.recipient);
});

test('a retried first page reports its result when a live reload overtakes it', async () => {
  const retryPage = deferred();
  const mutation = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: /status=failed/, body: page([failed]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202, delay: mutation.promise },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  await user.click(await screen.findByRole('button', { name: `Retry email to ${failed.recipient}` }));
  const filter = screen.getByLabelText('Show');
  routes.push({ path: /status=queued/, status: 503, body: { title: 'List unavailable', status: 503 } });
  await user.selectOptions(filter, 'queued');
  const retry = await screen.findByRole('button', { name: 'Try again' });
  routes.push({ path: /status=queued/, body: page([failed]), delay: retryPage.promise });
  await user.click(retry);
  expect(screen.getByRole('table').parentElement).toHaveAttribute('aria-busy', 'true');
  routes.push({ path: /status=queued/, body: page([{ ...failed, recipient: 'newer@example.org', status: 'queued' }]) });
  mutation.resolve();
  expect(await screen.findByText('newer@example.org')).toBeVisible();
  retryPage.resolve();
  expect(await screen.findByText('Retry loading queued email deliveries: 1 entries loaded.')).toBeVisible();
  expect(screen.getByRole('table')).not.toHaveTextContent(failed.recipient);
});

test('retrying a list by keyboard focuses the resulting list status', async () => {
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', status: 503, body: { title: 'Unavailable' } },
  ];
  const user = userEvent.setup();
  fakeApi(routes);
  renderApp('/email-deliveries');
  const retry = await screen.findByRole('button', { name: 'Try again' });
  routes.push({ path: '/email-deliveries', body: page([failed]) });
  for (let i = 0; i < 20 && document.activeElement !== retry; i++) {
    await user.tab();
  }
  expect(retry).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByText('1 entries loaded.')).toHaveFocus();
});

test.each(['load more', 'retry', 'move away'])('final table page respects keyboard focus: %s', async (scenario) => {
  const held = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed], 'next') },
  ];
  fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  let button = await screen.findByRole('button', { name: 'Load more' });
  for (let i = 0; i < 20 && document.activeElement !== button; i++) {
    await user.tab();
  }
  if (scenario === 'retry') {
    routes.push({ path: /cursor=next/, status: 503, body: { title: 'Next page unavailable' } });
    await user.keyboard('{Enter}');
    button = await screen.findByRole('button', { name: 'Try loading more again' });
  }
  routes.push({
    path: /cursor=next/,
    body: page([{ ...failed, id: 'later', recipient: 'later@example.org' }]),
    delay: held.promise,
  });
  expect(button).toHaveFocus();
  await user.keyboard('{Enter}');
  if (scenario === 'move away') {
    await user.tab({ shift: true });
    expect(screen.getByRole('button', { name: 'Retry email to new@example.org' })).toHaveFocus();
  }
  held.resolve();
  const result = await screen.findByText('2 entries loaded.');
  if (scenario === 'move away') {
    expect(screen.getByRole('button', { name: 'Retry email to new@example.org' })).toHaveFocus();
  } else {
    expect(result).toHaveFocus();
  }
});

test('no failed deliveries means nothing to do', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([]) },
  ]);
  renderApp('/email-deliveries');
  expect(await screen.findByText('No failed email deliveries need your attention.')).toBeInTheDocument();
});

test('access denials are listed with readable reasons', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    {
      path: '/access-denials',
      body: page([
        {
          id: 'd1',
          occurredAt: '2026-01-01T10:00:00Z',
          callerKind: 'member',
          callerId: 'x',
          operation: 'GET /api/management/v1/members',
          reason: 'forbidden',
        },
      ]),
    },
  ]);
  renderApp('/access-denials');
  expect(await screen.findByRole('cell', { name: 'No permission' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Member' })).toBeInTheDocument();
});

test('turning off notification emails saves the setting', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    {
      method: 'PATCH',
      path: '/me/notification-settings',
      body: { ...administrator, notificationEmailsEnabled: false },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/settings');
  await user.click(await screen.findByLabelText('Send me notification emails'));
  await user.click(screen.getByRole('button', { name: 'Save settings' }));
  expect(await screen.findByRole('status')).toHaveTextContent('You will no longer receive notification emails.');
  expect(calls.find((c) => c.method === 'PATCH')?.body).toEqual({ enabled: false });
});
