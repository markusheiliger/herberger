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
