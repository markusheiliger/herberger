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

test('retrying removes a queued delivery from the default Failed view', async () => {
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
  expect(screen.getByLabelText('Show')).toHaveValue('failed');
  expect(screen.queryByRole('cell', { name: 'new@example.org' })).not.toBeInTheDocument();
  expect(screen.getByText('No email has failed. Nothing needs your attention.')).toBeInTheDocument();
});

test('retrying keeps the queued delivery visible in the All view', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  await user.selectOptions(await screen.findByLabelText('Show'), '');
  await user.click(await screen.findByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByRole('status')).toHaveTextContent('The email to new@example.org is queued again.');
  expect(screen.getByRole('cell', { name: 'Queued' })).toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'new@example.org' })).toBeInTheDocument();
  expect(screen.queryByText(failed.lastError)).not.toBeInTheDocument();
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
