import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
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

test('an uncertain delivery can be retried and its exact receipt followed', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: () => page(calls.some((call) => call.method === 'POST') ? [] : [failed]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
    {
      path: /\/retries\//,
      body: () => ({
        status: calls.filter((call) => call.path.includes('/retries/')).length === 1 ? 'queued' : 'sent',
      }),
    },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  expect(await screen.findByRole('cell', { name: 'Delivery uncertain' })).toBeInTheDocument();
  expect(calls[1]?.path).toContain('status=failed');
  await user.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByRole('status')).toHaveTextContent('The email to new@example.org is queued again.');
  const operationId = new URLSearchParams(calls.find((call) => call.method === 'POST')?.path.split('?')[1]).get(
    'operationId',
  );
  expect(operationId).toMatch(/^[0-9a-f-]{36}$/);
  const path = `/email-deliveries/${failed.id}/retries/${operationId}`;
  expect(calls.filter((call) => call.path.includes('/retries/')).map((call) => call.path)).toEqual([path]);
  await user.click(screen.getByRole('button', { name: /Check retry status/ }));
  expect(await screen.findByText('new@example.org: Sent')).toHaveFocus();
});

test('no failed deliveries means nothing to do', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([]) },
  ]);
  renderApp('/email-deliveries');
  expect(await screen.findByText('No email has failed. Nothing needs your attention.')).toBeInTheDocument();
});

test('an empty email delivery filter updates the existing live status without moving focus', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { path: /^\/email-deliveries\?status=sent&/, body: page([]) },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  const status = await screen.findByText('1 shown');
  const filter = screen.getByLabelText('Show');
  await user.selectOptions(filter, 'sent');
  expect(await screen.findByText('There are no email deliveries to show.')).toBe(status);
  expect(status).toHaveAttribute('aria-live', 'polite');
  expect(filter).toHaveFocus();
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
