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
  lastError: 'Relay refused the connection.',
  createdAt: '2026-01-01T10:00:00Z',
};

test('failed deliveries are listed by default and can be retried', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  expect(await screen.findByRole('cell', { name: 'Relay refused the connection.' })).toBeInTheDocument();
  expect(calls[1]?.path).toContain('status=failed');
  await user.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByRole('status')).toHaveTextContent('The email to new@example.org is queued again.');
  expect(screen.getByRole('cell', { name: 'Queued' })).toBeInTheDocument();
});

test('no failed deliveries means nothing to do', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([]) },
  ]);
  renderApp('/email-deliveries');
  expect(await screen.findByText('No email has failed. Nothing needs your attention.')).toBeInTheDocument();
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
