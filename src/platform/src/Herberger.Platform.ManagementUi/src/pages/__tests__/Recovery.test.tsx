import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { fakeApi } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test('an accepted recovery request does not confirm an account or email delivery', async () => {
  fakeApi([{ method: 'POST', path: '/auth/recovery', status: 202 }]);
  const user = userEvent.setup();
  renderApp('/recovery');
  await user.type(await screen.findByLabelText('Email address'), 'member@example.org');
  await user.click(screen.getByRole('button', { name: 'Send reset link' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Reset link request accepted.');
  expect(screen.getByText(/If an active account uses this address, a password reset email is queued/)).toBeVisible();
});
