import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import {
  administrator,
  deferred,
  fakeApi,
  unexpectedMessage,
  unexpectedProblem,
  type FakeRoute,
} from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test.each(['success', 'error'] as const)('consecutive Settings saves announce the same %s afresh', async (result) => {
  const success = result === 'success';
  const message = success ? 'You will receive notification emails.' : unexpectedMessage;
  const first = deferred();
  const second = deferred();
  const reply: FakeRoute = {
    method: 'PATCH',
    path: '/me/notification-settings',
    ...(success ? { body: administrator } : { status: 500, body: unexpectedProblem }),
  };
  const routes: FakeRoute[] = [{ path: '/me', body: administrator }];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/settings');
  const save = await screen.findByRole('button', { name: 'Save settings' });
  const region = screen.getByRole(success ? 'status' : 'alert');
  const otherRegion = screen.getByRole(success ? 'alert' : 'status');

  for (const response of [first, second]) {
    routes.push({ ...reply, delay: response.promise });
    await user.click(save);
    expect(save).toHaveAttribute('aria-busy', 'true');
    expect(region).toBeEmptyDOMElement();
    await act(async () => response.resolve());
    expect(screen.getByRole(success ? 'status' : 'alert')).toBe(region);
    expect(screen.getByRole(success ? 'alert' : 'status')).toBe(otherRegion);
    expect(region).toHaveTextContent(message);
    expect(otherRegion).toBeEmptyDOMElement();
    expect(screen.getAllByText(message)).toHaveLength(1);
  }
  expect(calls.filter(({ method }) => method === 'PATCH')).toHaveLength(2);
});

test.each(['committed', 'unavailable', 'different value'] as const)(
  'an unconfirmed notification preference save checks /me (%s)',
  async (firstCheck) => {
    const saved = { path: '/me', body: { ...administrator, notificationEmailsEnabled: false } };
    const patch = deferred();
    const automaticCheck = deferred();
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { method: 'PATCH', path: '/me/notification-settings', failure: 'body', delay: patch.promise },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/settings');
    const draft = await screen.findByRole('checkbox', { name: 'Send me notification emails' });
    const checkResult =
      firstCheck === 'committed'
        ? saved
        : firstCheck === 'unavailable'
          ? { path: '/me', status: 503 }
          : { path: '/me', body: administrator };
    routes.push({ ...checkResult, delay: automaticCheck.promise });

    await user.click(draft);
    const save = screen.getByRole('button', { name: 'Save settings' });
    await user.click(save);
    const announcement = screen.getByText('Saving settings…', { selector: '[aria-live="polite"]' });
    expect(save).toHaveFocus();
    await user.keyboard('{Enter}');
    await act(async () => patch.resolve());
    expect(announcement).toHaveTextContent('Checking saved preference…');
    expect(save).toHaveFocus();
    await user.keyboard('{Enter}');
    await act(async () => automaticCheck.resolve());

    if (firstCheck !== 'committed') {
      expect(await screen.findByRole('alert')).toHaveTextContent(
        firstCheck === 'unavailable' ? 'could not be checked' : 'does not match your submission',
      );
      expect(screen.getByText('Last confirmed preference: On.')).toBeVisible();
      expect(screen.getByText('Submitted preference: Off (not yet confirmed).')).toBeVisible();
      expect(draft).not.toBeChecked();
      await user.click(draft);
      await user.click(screen.getByRole('button', { name: 'Save settings' }));
      const explicitCheck = deferred();
      routes.push({ ...saved, delay: explicitCheck.promise });
      const check = screen.getByRole('button', { name: 'Check saved preference' });
      await user.click(check);
      expect(announcement).toHaveTextContent('Checking saved preference…');
      expect(check).toHaveFocus();
      await user.keyboard('{Enter}');
      await act(async () => explicitCheck.resolve());
    }
    expect(announcement).toBeEmptyDOMElement();
    expect(screen.getByText('You will no longer receive notification emails.')).toBeVisible();
    expect(screen.getByText('Last confirmed preference: Off.')).toBeVisible();
    expect(screen.queryByText(/not yet confirmed/)).not.toBeInTheDocument();
    if (firstCheck === 'committed') expect(draft).not.toBeChecked();
    else expect(draft).toBeChecked();
    expect(calls.filter(({ method }) => method === 'PATCH').map(({ body }) => body)).toEqual([{ enabled: false }]);
    expect(calls.filter(({ path }) => path === '/me')).toHaveLength(firstCheck === 'committed' ? 2 : 3);
  },
);

test('accepting a persistently different saved preference keeps a newer draft for a deliberate save', async () => {
  const response = deferred();
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { method: 'PATCH', path: '/me/notification-settings', status: 504, delay: response.promise },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/settings');
  const draft = await screen.findByRole('checkbox', { name: 'Send me notification emails' });
  const save = screen.getByRole('button', { name: 'Save settings' });
  await user.click(draft);
  await user.click(save);
  await user.click(draft);
  response.resolve();

  await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('does not match your submission'));
  await user.click(screen.getByRole('button', { name: 'Check saved preference' }));
  await user.click(await screen.findByRole('button', { name: 'Use checked preference (On)' }));

  expect(draft).toBeChecked();
  expect(save).toHaveFocus();
  expect(save).toHaveAttribute('aria-disabled', 'false');
  expect(screen.queryByText(/not yet confirmed/)).not.toBeInTheDocument();
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Your draft is unchanged.'));
  expect(calls.filter(({ method }) => method === 'PATCH').map(({ body }) => body)).toEqual([{ enabled: false }]);

  routes.push({ method: 'PATCH', path: '/me/notification-settings', body: administrator });
  await user.keyboard('{Enter}');
  expect(await screen.findByText('You will receive notification emails.')).toBeVisible();
  expect(calls.filter(({ method }) => method === 'PATCH').map(({ body }) => body)).toEqual([
    { enabled: false },
    { enabled: true },
  ]);
});

test('an antiforgery rejection keeps the preference draft and Save available without checking or replaying', async () => {
  const rejection = deferred();
  const detail = 'The request could not be verified. Reload the page and try again.';
  const calls = fakeApi([
    { path: '/me', body: administrator },
    {
      method: 'PATCH',
      path: '/me/notification-settings',
      status: 403,
      body: {
        type: 'https://herberger.app/problems/forbidden',
        title: "You don't have access to this.",
        status: 403,
        detail,
      },
      delay: rejection.promise,
    },
  ]);
  const user = userEvent.setup();
  renderApp('/settings');
  const draft = await screen.findByRole('checkbox', { name: 'Send me notification emails' });
  const save = screen.getByRole('button', { name: 'Save settings' });
  await user.click(draft);
  await user.click(save);
  await act(async () => rejection.resolve());

  expect(screen.getByRole('alert')).toHaveTextContent(detail);
  expect(save).toHaveFocus();
  expect(save).toHaveAttribute('aria-disabled', 'false');
  expect(draft).not.toBeChecked();
  expect(screen.getByText('Last confirmed preference: On.')).toBeVisible();
  expect(screen.queryByRole('button', { name: 'Check saved preference' })).not.toBeInTheDocument();
  expect(calls.map(({ method, path }) => [method, path])).toEqual([
    ['GET', '/me'],
    ['PATCH', '/me/notification-settings'],
  ]);
});

test.each([401, 403])('a denied preference check (%i) preserves the unconfirmed save and its draft', async (status) => {
  const routes: FakeRoute[] = [
    { path: '/me', body: administrator },
    { method: 'PATCH', path: '/me/notification-settings', failure: 'body' },
  ];
  const calls = fakeApi(routes);
  const user = userEvent.setup();
  renderApp('/settings');
  const draft = await screen.findByRole('checkbox', { name: 'Send me notification emails' });
  routes.push({ path: '/me', status });
  await user.click(draft);
  await user.click(screen.getByRole('button', { name: 'Save settings' }));

  const notice = await screen.findByText(/The save could not be confirmed/);
  expect(notice).toHaveTextContent(status === 401 ? 'Sign in again' : 'Ask one of the club’s administrators');
  expect(notice).toHaveFocus();
  expect(draft).not.toBeChecked();
  expect(screen.getByText('Last confirmed preference: On.')).toBeVisible();
  expect(screen.getByText('Submitted preference: Off (not yet confirmed).')).toBeVisible();
  expect(
    screen.queryByRole('button', { name: /save settings|check saved preference|use checked preference/i }),
  ).toBeNull();
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
  expect(calls.filter(({ method }) => method === 'PATCH')).toHaveLength(1);
  expect(calls.filter(({ path }) => path === '/me')).toHaveLength(2);
});
