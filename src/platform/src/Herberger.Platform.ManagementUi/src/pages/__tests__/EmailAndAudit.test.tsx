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

test.each(['sent', 'failed'])('retry leaves the failed filter while queued and reports %s', async (outcome) => {
  const failedList = { path: '/email-deliveries', body: page([failed]) };
  const current = { ...failed, status: 'queued', attemptCount: 0 };
  const calls = fakeApi([
    { path: '/me', body: administrator },
    failedList,
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 202 },
    { path: `/email-deliveries/${failed.id}`, body: current },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  expect(await screen.findByRole('cell', { name: 'Relay refused the connection.' })).toBeInTheDocument();
  expect(calls[1]?.path).toContain('status=failed');
  failedList.body = page([]);
  await user.click(screen.getByRole('button', { name: 'Retry email to new@example.org' }));
  expect(await screen.findByText('The email to new@example.org is queued for another attempt.')).toBeVisible();
  expect(await screen.findByText('No email has failed. Nothing needs your attention.')).toBeVisible();
  expect(screen.queryByRole('cell', { name: 'Queued' })).not.toBeInTheDocument();

  current.status = outcome;
  if (outcome === 'failed') {
    failedList.body = page([failed]);
    expect(await screen.findByText(/email to new@example.org failed again/, {}, { timeout: 3000 })).toBeVisible();
    expect(await screen.findByRole('button', { name: 'Retry email to new@example.org' })).toBeVisible();
  } else {
    expect(await screen.findByText('The email to new@example.org was sent.', {}, { timeout: 3000 })).toBeVisible();
  }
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
