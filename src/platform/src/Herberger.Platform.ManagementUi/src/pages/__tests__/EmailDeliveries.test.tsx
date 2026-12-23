import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

const failed = {
  id: 'delivery-one',
  recipient: 'cole@example.org',
  template: 'invitation',
  status: 'failed',
  attemptCount: 3,
  lastError: 'The mail server was unavailable.',
  createdAt: '2026-01-01T10:00:00Z',
};

test('a pending email retry blocks other rows without losing its feedback', async () => {
  const second = { ...failed, id: 'delivery-two', recipient: 'second@example.org' };
  let release: () => void = () => undefined;
  const delay = new Promise<void>((resolve) => {
    release = resolve;
  });
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/email-deliveries', body: page([failed, second]) },
    { method: 'POST', path: `/email-deliveries/${failed.id}/retry`, status: 204, delay },
    { method: 'POST', path: `/email-deliveries/${second.id}/retry`, status: 204 },
  ]);
  const user = userEvent.setup();
  renderApp('/email-deliveries');
  const firstRetry = await screen.findByRole('button', { name: 'Retry email to cole@example.org' });
  const secondRetry = screen.getByRole('button', { name: 'Retry email to second@example.org' });
  await user.click(firstRetry);
  expect(firstRetry).toHaveTextContent('Retrying…');
  expect(secondRetry).toBeDisabled();
  await user.click(secondRetry);
  await user.click(firstRetry);
  expect(firstRetry).toHaveAttribute('aria-busy', 'true');
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(1);
  release();
  expect(await screen.findByRole('status')).toHaveTextContent('The email to cole@example.org is queued again.');
  expect(secondRetry).toBeEnabled();
  await user.click(secondRetry);
  expect(calls.filter((call) => call.method === 'POST')).toHaveLength(2);
});
