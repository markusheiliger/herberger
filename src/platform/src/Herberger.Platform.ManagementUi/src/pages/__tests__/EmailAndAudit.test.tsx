import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, assert, expect, test, vi } from 'vitest';
import {
  administrator,
  deferred,
  fakeApi,
  page,
  unexpectedMessage,
  unexpectedProblem,
  type FakeRoute,
} from '../../test/fakeApi';
import { expectModalDenial, renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
  sessionStorage.clear();
});

const failed = {
  id: '00000000-0000-0000-0000-0000000000e1',
  template: 'invitation',
  recipient: 'new@example.org',
  status: 'failed',
  attemptCount: 4,
  lastError: 'Relay refused the connection.',
  createdAt: '2026-01-01T10:00:00Z',
};

test('failed email tracking writes warn once while in-tab status checks continue without replay', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new DOMException('Storage is full', 'QuotaExceededError');
  });
  const receiptPath = /\/retries\//;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { path: '/teams', body: page([]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
    { path: receiptPath, body: { status: 'queued' } },
  ];
  const calls = fakeApi(routes);
  const started = await act(async () => renderApp('/email-deliveries'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: `Retry email to ${failed.recipient}` })));
  const background = within(screen.getByRole('region', { name: 'Background operations' }));
  const warning = background.getByRole('alert');
  expect(warning).toHaveTextContent('This tab could not save Background operations progress.');
  expect(warning).toHaveTextContent(/still available.*in this tab.*reload/i);
  expect(warning).toHaveTextContent(/Email deliveries.*does not mean.*failed.*Do not resubmit/);
  expect(background.getByText(/Queued for delivery/)).toBeVisible();
  await act(async () => fireEvent.click(screen.getByRole('link', { name: 'Teams' })));
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1000));
  await tick();
  await tick();
  expect(calls.filter(({ path }) => receiptPath.test(path))).toHaveLength(2);
  expect(background.getByRole('alert')).toBe(warning);
  expect(screen.getAllByText(/could not save Background operations progress/)).toEqual([warning]);
  routes.push({ path: receiptPath, body: { status: 'sent' } });
  await tick();
  expect(background.getByText(`Email to ${failed.recipient}: Sent.`)).toBeVisible();

  started.unmount();
  await act(async () => renderApp('/teams'));
  await tick();
  expect(screen.queryByRole('region', { name: 'Background operations' })).not.toBeInTheDocument();
  expect(calls.filter(({ path }) => receiptPath.test(path))).toHaveLength(3);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test.each(['sent', 'failed'])('a requeued delivery leaves the failed filter and reports when %s', async (result) => {
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/teams', body: page([]) },
    { path: '/email-deliveries', body: page([failed]) },
    { path: /\/retries\//, body: { status: 'queued' } },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  const started = await act(async () => renderApp('/email-deliveries'));
  expect(screen.getByRole('cell', { name: 'Relay refused the connection.' })).toBeInTheDocument();
  expect(calls[1]?.path).toContain('status=failed');
  routes.push({ path: /status=failed/, body: page([]) });
  await user.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByRole('status')).toHaveTextContent('The email to new@example.org is queued again.');
  expect(await screen.findByText(/No email has failed/)).toBeInTheDocument();
  expect(screen.queryByRole('cell', { name: 'Queued' })).not.toBeInTheDocument();
  await user.click(screen.getByRole('link', { name: 'Teams' }));
  expect(screen.getByText('Email to new@example.org: Queued for delivery.')).toBeInTheDocument();
  started.unmount();
  const resumed = renderApp('/email-deliveries');
  expect(await screen.findByText('Email to new@example.org: Queued for delivery.')).toBeInTheDocument();
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
  // Settle the delivery only after the resumed list loaded, so the row can only come from the receipt's reload.
  expect(await screen.findByText(/No email has failed/)).toBeInTheDocument();
  const settled = { ...failed, status: result, lastError: result === 'failed' ? 'Relay still unavailable.' : null };
  routes.push({ path: /\/retries\//, body: { status: result } });
  if (result === 'failed') routes.push({ path: /status=failed/, body: page([settled]) });
  if (result === 'sent') {
    expect(
      await screen.findByText('The email to new@example.org was sent.', {}, { timeout: 3000 }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('cell', { name: 'new@example.org' })).not.toBeInTheDocument();
  } else {
    expect(
      await screen.findByRole('cell', { name: 'Relay still unavailable.' }, { timeout: 3000 }),
    ).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('The email to new@example.org failed again.');
  }
  resumed.unmount();
  renderApp('/teams');
  expect(
    await screen.findByText(
      result === 'sent'
        ? 'Email to new@example.org: Sent.'
        : 'Email to new@example.org: Delivery failed again. Check the last error before retrying.',
    ),
  ).toBeInTheDocument();
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
  expect(screen.getByRole('alert')).toBeEmptyDOMElement();
});

test('email retry status recovers from an outage but pauses on denial without losing its receipt', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { path: '/teams', body: page([{ id: 'team', name: 'U17', archived: false, version: 1 }]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
  ];
  const calls = fakeApi(routes);
  const started = await act(async () => renderApp('/email-deliveries'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Retry email to new@example.org' })));
  const post = calls.find(({ method }) => method === 'POST');
  assert.isDefined(post);
  const retryId = new URLSearchParams(post.path.split('?')[1]).get('operationId');
  assert.isNotNull(retryId);
  const path = `/email-deliveries/${failed.id}/retries/${retryId}`;
  const background = () => within(screen.getByRole('region', { name: 'Background operations' }));
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(1000));

  routes.push({ path, status: 503 });
  await tick();
  expect(background().getByText(/Delivery status is unavailable/)).toHaveTextContent(
    /new@example\.org: .*automatically/,
  );
  routes.push({ path, body: { status: 'queued' } });
  await tick();
  expect(background().getByText(/Queued for delivery/)).toBeInTheDocument();
  await act(async () => fireEvent.click(screen.getByRole('link', { name: 'Teams' })));
  fireEvent.click(screen.getByRole('button', { name: 'Archive team U17' }));
  const dialog = screen.getByRole('dialog', { name: 'Archive team' });
  routes.push({ path, status: 403, body: { title: 'Forbidden', contact: 'Ada Admin' } });
  await tick();
  const context = /delivery status could not be checked.*Ask Ada Admin/;
  const feedback = expectModalDenial(dialog, context);
  expect(feedback.getByText(context)).not.toHaveTextContent(failed.recipient);
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  const denial = background().getByRole('alert');
  expect(denial).toHaveTextContent('Ask Ada Admin, one of the club’s administrators');
  expect(denial).toHaveTextContent('The Platform accepted the email retry, but delivery status could not be checked.');
  expect(denial).not.toHaveTextContent(failed.recipient);
  expect(background().queryByText(/automatically|queued for delivery/i)).not.toBeInTheDocument();
  await act(async () => vi.advanceTimersByTimeAsync(15_000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(3);
  expect(calls.filter((call) => call.method === 'POST')).toEqual([post]);

  started.unmount();
  routes.push({ path, body: { status: 'sent' } });
  await act(async () => renderApp('/email-deliveries'));
  await tick();
  expect(background().getByText('Email to new@example.org: Sent.')).toBeInTheDocument();
  expect(calls.filter((call) => call.path === path)).toHaveLength(4);
  expect(calls.filter((call) => call.method === 'POST')).toEqual([post]);
});

test('a denied delivery list suppresses late email retry feedback until an authorized session recovers the receipt', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const listDenial = deferred();
  const acceptance = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed], 'next') },
    { path: /cursor=next/, status: 401, delay: listDenial.promise },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202, delay: acceptance.promise },
  ];
  const calls = fakeApi(routes);
  const background = () => within(screen.getByRole('region', { name: 'Background operations' }));
  const started = await act(async () => renderApp('/email-deliveries'));
  fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: `Retry email to ${failed.recipient}` })));
  const post = calls.find((call) => call.method === 'POST');
  assert.isDefined(post);
  const retryId = new URLSearchParams(post.path.split('?')[1]).get('operationId');
  assert.isNotNull(retryId);
  const path = `/email-deliveries/${failed.id}/retries/${retryId}`;
  await act(async () => listDenial.resolve());
  expect(background().getByRole('alert')).toHaveTextContent('It is not known whether the Platform accepted');

  await act(async () => acceptance.resolve());
  expect(background().getByRole('alert')).toHaveTextContent('The Platform accepted the email retry');
  expect(document.body).not.toHaveTextContent(failed.recipient);
  expect(screen.getByTestId('background-progress')).toBeEmptyDOMElement();
  await act(async () => vi.advanceTimersByTimeAsync(6000));
  expect(calls.filter((call) => call.path === path)).toHaveLength(0);

  started.unmount();
  routes.push({ path: '/email-deliveries', body: page([]) }, { path, body: { status: 'sent' } });
  await act(async () => renderApp('/email-deliveries'));
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(background().getByText(`Email to ${failed.recipient}: Sent.`)).toBeInTheDocument();
  expect(calls.filter((call) => call.path === path)).toHaveLength(1);
  expect(calls.filter((call) => call.method === 'POST')).toEqual([post]);
});

test('no failed deliveries means nothing to do', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([]) },
  ]);
  await act(async () => renderApp('/email-deliveries'));
  expect(screen.getByText('No email has failed. Nothing needs your attention.')).toBeInTheDocument();
});

test.each(['before the deadline', 'after reload'])('the exact email retry is confirmed %s', async (recovery) => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  const response = deferred();
  const other = { ...failed, id: '00000000-0000-0000-0000-0000000000e2', recipient: 'other@example.org' };
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed, other]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202, delay: response.promise },
  ];
  const calls = fakeApi(routes);
  const started = await act(async () => renderApp('/email-deliveries'));
  const retry = screen.getByRole('button', { name: 'Retry email to new@example.org' });
  fireEvent.click(retry);
  expect(retry).toHaveTextContent('Retrying…');
  expect(retry).toHaveAccessibleName('Retrying… email to new@example.org');
  fireEvent.click(retry);
  expect(screen.getByText('Retrying email to new@example.org.')).toHaveAttribute('aria-live', 'polite');
  expect(screen.queryByText('Retrying email to other@example.org.')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Retry email to other@example.org' })).toBeDisabled();
  const id = calls.find((call) => call.method === 'POST')?.path.split('operationId=')[1];
  expect(id).toBeTruthy();
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  const background = within(screen.getByRole('region', { name: 'Background operations' }));
  expect(background.getByText(/Checking whether the Platform accepted the request/)).toBeInTheDocument();
  if (recovery === 'after reload') {
    routes.push({ path: `/email-deliveries/${failed.id}/retries/${id}`, status: 503 });
    vi.setSystemTime(Date.now() + 29_000);
    await act(async () => vi.advanceTimersByTimeAsync(1000));
    expect(screen.getByRole('alert')).toHaveTextContent('The Platform has not confirmed the request');
    started.unmount();
    await act(async () => renderApp('/email-deliveries'));
    expect(screen.getByText(/This tab will keep checking automatically/)).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /^(Retry|Retrying…) email to new@example\.org$/ }),
    ).not.toBeInTheDocument();
  } else {
    expect(retry).toBeInTheDocument();
    expect(retry).toHaveAttribute('aria-disabled', 'true');
  }
  const path = `/email-deliveries/${failed.id}/retries/${id}`;
  routes.push({ path: /status=failed/, body: page([other]) }, { path, body: { status: 'queued' } });
  await act(async () => vi.advanceTimersByTimeAsync(recovery === 'after reload' ? 5000 : 1000));
  expect(screen.queryByText('Retrying email to new@example.org.')).not.toBeInTheDocument();
  expect(screen.getByText('Email to new@example.org: Queued for delivery.')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Retry email to other@example.org' })).toBeEnabled();
  expect(screen.queryByRole('cell', { name: 'new@example.org' })).not.toBeInTheDocument();
  routes.push({ path, body: { status: 'sent' } });
  await act(async () => vi.advanceTimersByTimeAsync(1000));
  expect(screen.getByText('The email to new@example.org was sent.')).toBeInTheDocument();
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(1);
});

test('an email submission that never committed can be retried deliberately with the same ID', async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  const target = `/email-deliveries/${failed.id}/retry`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: target, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const posts = () => calls.filter(({ method }) => method === 'POST').map(({ path }) => path);
  const retry = () => screen.getByRole('button', { name: 'Retry submission email to new@example.org' });
  await act(async () => renderApp('/email-deliveries'));
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  });
  const [original] = posts();
  assert.isDefined(original);
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(retry()).toHaveTextContent('Retry submission');
  expect(posts()).toEqual([original]);

  routes.push({ method: 'POST', path: target, status: 202 }, { path: /status=failed/, body: page([]) });
  await act(async () => {
    fireEvent.click(retry());
  });
  expect(screen.getByText('Email to new@example.org: Queued for delivery.')).toBeInTheDocument();
  expect(posts()).toEqual([original, original]);
});

test('a temporary receipt-check failure announces that the original email retry is still unconfirmed', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const target = `/email-deliveries/${failed.id}/retry`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: target, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const posts = () => calls.filter(({ method }) => method === 'POST');
  const originalAction = { name: 'Retry email to new@example.org' };
  const retryAction = { name: 'Retry submission email to new@example.org' };
  const tick = () => act(async () => vi.advanceTimersByTimeAsync(5000));
  await act(async () => renderApp('/email-deliveries'));
  await act(async () => fireEvent.click(screen.getByRole('button', originalAction)));
  const [original] = posts();
  assert.isDefined(original);
  const retryId = new URLSearchParams(original.path.split('?')[1]).get('operationId');
  assert.isNotNull(retryId);
  const path = `/email-deliveries/${failed.id}/retries/${retryId}`;
  const operations = within(screen.getByRole('region', { name: 'Background operations' }));

  routes.push({ path, status: 404 });
  await tick();
  expect(screen.getByRole('alert')).toHaveTextContent('No receipt was found');
  screen.getByRole('button', retryAction).focus();

  routes.push({ path, status: 503 });
  await tick();
  const feedback =
    'The receipt check is unavailable. The original email retry is still unconfirmed. This tab will keep checking automatically.';
  expect(operations.getByText(`new@example.org: ${feedback}`)).toBeVisible();
  const alert = screen.getByRole('alert');
  expect(alert).toHaveAttribute('aria-live', 'assertive');
  expect(alert).toHaveTextContent(feedback);
  expect(alert).not.toHaveTextContent('No receipt was found');
  expect(screen.queryByRole('button', originalAction)).not.toBeInTheDocument();
  expect(screen.queryByRole('button', retryAction)).not.toBeInTheDocument();
  expect(screen.getByRole('combobox', { name: 'Show' })).toHaveFocus();

  routes.push({ path, status: 404 });
  await tick();
  expect(screen.getByRole('button', retryAction)).toBeEnabled();
  routes.push({ path, body: { status: 'sent' } }, { path: /status=failed/, body: page([]) });
  await tick();
  expect(operations.getByText('Email to new@example.org: Sent.')).toBeVisible();
  expect(calls.filter((call) => call.path === path)).toHaveLength(4);
  expect(posts()).toEqual([original]);
});

test.each([
  'access denial',
  'antiforgery rejection',
  'ended session denial',
  'rejected resubmission',
  'receipt denial before acceptance',
  'receipt denial before rejection',
])('email receipt recovery after %s', async (response) => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const late = deferred();
  const target = `/email-deliveries/${failed.id}/retry`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: target, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const retryPosts = () =>
    calls
      .filter(({ method, path }) => method === 'POST' && path.startsWith('/email-deliveries/'))
      .map(({ path }) => path);
  const background = () => within(screen.getByRole('region', { name: 'Background operations' }));
  const originalAction = { name: 'Retry email to new@example.org' };
  const retryAction = { name: 'Retry submission email to new@example.org' };
  const started = await act(async () => renderApp('/email-deliveries'));
  await act(async () => fireEvent.click(screen.getByRole('button', originalAction)));
  const [original] = retryPosts();
  assert.isDefined(original);
  const retryId = new URLSearchParams(original.split('?')[1]).get('operationId');
  assert.isNotNull(retryId);
  const path = `/email-deliveries/${failed.id}/retries/${retryId}`;
  const checks = () => calls.filter((call) => call.path === path);
  routes.push({ path, status: 404 });
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(background().getByText(/No receipt was found/)).toBeInTheDocument();
  expect(checks()).toHaveLength(1);

  const receiptDenied = response.startsWith('receipt denial');
  const accepted = response === 'receipt denial before acceptance';
  routes.push({
    method: 'POST',
    path: target,
    ...(response === 'rejected resubmission' || receiptDenied
      ? { status: accepted ? 202 : 422 }
      : {
          status: 403,
          body:
            response === 'antiforgery rejection'
              ? { title: 'Forbidden', detail: 'The request could not be verified. Reload the page and try again.' }
              : { title: 'Forbidden', contact: 'Ada Admin' },
        }),
    ...(receiptDenied || response === 'ended session denial' ? { delay: late.promise } : {}),
  });
  await act(async () => fireEvent.click(screen.getByRole('button', retryAction)));
  if (receiptDenied) {
    routes.push({ path, status: 403, body: { title: 'Forbidden', contact: 'Ada Admin' } });
    await act(async () => vi.advanceTimersByTimeAsync(1000));
    expect(background().getByRole('alert')).toHaveTextContent('Ask Ada Admin, one of the club’s administrators');

    await act(async () => late.resolve());
    const denial = background().getByRole('alert');
    expect(denial).toHaveTextContent('Ask Ada Admin, one of the club’s administrators');
    expect(denial).toHaveTextContent(
      accepted
        ? 'The Platform accepted the email retry, but delivery status could not be checked.'
        : 'It is not known whether the Platform accepted the original email retry request.',
    );
    expect(screen.getByRole('region', { name: 'Background operations' })).not.toHaveTextContent(failed.recipient);
    expect(screen.queryByText(/is queued again|rejected the resubmission|keep checking/i)).not.toBeInTheDocument();
    await act(async () => vi.advanceTimersByTimeAsync(15_000));
    expect(checks()).toHaveLength(2);

    started.unmount();
    await act(async () => renderApp('/email-deliveries'));
    if (accepted) expect(background().getByText('Email to new@example.org: Queued for delivery.')).toBeInTheDocument();
  } else if (response === 'access denial') {
    const denial = background().getByRole('alert');
    expect(denial).toHaveTextContent('Ask Ada Admin, one of the club’s administrators');
    expect(denial).toHaveTextContent('It is not known whether the Platform accepted the original email retry request.');
    expect(denial).not.toHaveTextContent(failed.recipient);
    expect(screen.queryByRole('button', originalAction)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', retryAction)).not.toBeInTheDocument();
    await act(async () => vi.advanceTimersByTimeAsync(15_000));
    expect(checks()).toHaveLength(1);
    started.unmount();
    await act(async () => renderApp('/email-deliveries'));
  } else if (response === 'ended session denial') {
    routes.push({ method: 'POST', path: '/auth/sign-out', status: 204 });
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign out' })));
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    routes.push({ method: 'POST', path: '/auth/sign-in', status: 204 }, { path: '/teams', body: page([]) });
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Sign in' })));
    expect(background().queryByRole('alert')).not.toBeInTheDocument();
    await act(async () => late.resolve());
    expect(background().queryByRole('alert')).not.toBeInTheDocument();
  } else {
    expect(screen.getByRole('alert')).toHaveTextContent(
      response === 'antiforgery rejection'
        ? 'Reload the page and try again. This tab will keep checking whether the Platform accepted the original request.'
        : 'The Platform rejected the resubmission. This tab will keep checking whether it accepted the original request.',
    );
    expect(background().getByText(/Checking whether the Platform accepted the request/)).toBeInTheDocument();
  }
  routes.push({ path, body: { status: 'sent' } }, { path: /status=failed/, body: page([]) });
  await act(async () => vi.advanceTimersByTimeAsync(accepted ? 1000 : 5000));
  expect(background().getByText('Email to new@example.org: Sent.')).toBeInTheDocument();
  expect(checks()).toHaveLength(receiptDenied ? 3 : 2);
  expect(retryPosts()).toEqual([original, original]);
});

test('a rejected email retry displays both the failure and the next step', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 500, body: unexpectedProblem },
  ]);
  renderApp('/email-deliveries');
  fireEvent.click(await screen.findByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByText(unexpectedMessage)).toBeVisible();
});

test('a definitive first email submission denial does not leave a receipt to check', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 403, body: { title: 'Forbidden' } },
  ]);
  const started = await act(async () => renderApp('/email-deliveries'));
  await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Retry email to new@example.org' })));
  expect(screen.getByRole('alert')).toHaveTextContent('Forbidden');
  expect(screen.queryByRole('region', { name: 'Background operations' })).not.toBeInTheDocument();
  started.unmount();
  await act(async () => renderApp('/email-deliveries'));
  await act(async () => vi.advanceTimersByTimeAsync(15_000));
  expect(calls.filter(({ path }) => path.includes('/retries/'))).toHaveLength(0);
  expect(calls.filter(({ method }) => method === 'POST')).toHaveLength(1);
});

test('a competing email retry ends tracking only after the current delivery can be checked', async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  const target = `/email-deliveries/${failed.id}/retry`;
  const exact = `/email-deliveries?deliveryId=${failed.id}&limit=1`;
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: target, failure: 'transport' },
  ];
  const calls = fakeApi(routes);
  const retry = () => screen.getByRole('button', { name: 'Retry submission email to new@example.org' });
  const posts = () => calls.filter(({ method }) => method === 'POST').map(({ path }) => path);
  await act(async () => renderApp('/email-deliveries'));
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  });
  const [original] = posts();
  assert.isDefined(original);
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(retry()).toHaveTextContent('Retry submission');

  routes.push({ method: 'POST', path: target, status: 409 }, { path: exact, status: 503 });
  await act(async () => {
    fireEvent.click(retry());
  });
  await act(async () => vi.advanceTimersByTimeAsync(0));
  expect(screen.queryByRole('button', { name: 'Retry email to new@example.org' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Retry submission email to new@example.org' })).not.toBeInTheDocument();
  expect(screen.getByRole('alert')).toHaveTextContent('The retry could not be reconciled');
  expect(screen.queryByRole('button', { name: /Dismiss result/ })).not.toBeInTheDocument();

  routes.push(
    { path: exact, body: page([{ ...failed, status: 'queued' }]) },
    { path: /status=failed/, body: page([]) },
  );
  await act(async () => vi.advanceTimersByTimeAsync(5000));
  expect(screen.getByRole('button', { name: 'Dismiss result for new@example.org' })).toBeEnabled();
  expect(screen.getByRole('alert')).toHaveTextContent('this delivery is no longer retryable');
  expect(screen.getByText('No email has failed. Nothing needs your attention.')).toBeInTheDocument();
  expect(screen.queryByText(/is queued again|Queued for delivery/)).not.toBeInTheDocument();
  expect(calls.at(-1)?.path).toBe('/email-deliveries?status=failed&limit=50');
  expect(posts()).toEqual([original, original]);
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
  await act(async () => renderApp('/access-denials'));
  expect(screen.getByRole('cell', { name: 'No permission' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Member' })).toBeInTheDocument();
});

test.each([
  { enabled: false, notice: 'You will no longer receive notification emails.' },
  { enabled: true, notice: 'You will receive notification emails.' },
])('saving notification emails as $enabled updates the setting', async ({ enabled, notice }) => {
  const calls = fakeApi([
    { path: '/me', body: { ...administrator, notificationEmailsEnabled: !enabled } },
    {
      method: 'PATCH',
      path: '/me/notification-settings',
      body: { ...administrator, notificationEmailsEnabled: enabled },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/settings');
  await user.click(await screen.findByLabelText('Send me notification emails'));
  await user.click(screen.getByRole('button', { name: 'Save settings' }));
  expect(await screen.findByRole('status')).toHaveTextContent(notice);
  expect(calls.find((c) => c.method === 'PATCH')?.body).toEqual({ enabled });
});
