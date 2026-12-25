import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, type FakeRoute } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

test.each(['committed', 'unavailable', 'different value'] as const)(
  'an unconfirmed notification preference save checks /me (%s)',
  async (firstCheck) => {
    const saved = { path: '/me', body: { ...administrator, notificationEmailsEnabled: false } };
    const routes: FakeRoute[] = [
      { path: '/me', body: administrator },
      { method: 'PATCH', path: '/me/notification-settings', failure: 'body' },
    ];
    const calls = fakeApi(routes);
    const user = userEvent.setup();
    renderApp('/settings');
    const draft = await screen.findByRole('checkbox', { name: 'Send me notification emails' });
    routes.push(
      firstCheck === 'committed'
        ? saved
        : firstCheck === 'unavailable'
          ? { path: '/me', status: 503 }
          : { path: '/me', body: administrator },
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

      expect(await screen.findByRole('alert')).toHaveTextContent('does not match your submission');
      await user.click(screen.getByRole('button', { name: 'Check saved preference' }));
      await user.click(await screen.findByRole('button', { name: 'Use checked preference (On)' }));

      expect(draft).toBeChecked();
      expect(save).toHaveFocus();
      expect(save).toHaveAttribute('aria-disabled', 'false');
      expect(screen.queryByText(/not yet confirmed/)).not.toBeInTheDocument();
      expect(await screen.findByRole('status')).toHaveTextContent('Your draft is unchanged.');
      expect(calls.filter(({ method }) => method === 'PATCH').map(({ body }) => body)).toEqual([{ enabled: false }]);

      routes.push({ method: 'PATCH', path: '/me/notification-settings', body: administrator });
      await user.keyboard('{Enter}');
      expect(await screen.findByText('You will receive notification emails.')).toBeVisible();
      expect(calls.filter(({ method }) => method === 'PATCH').map(({ body }) => body)).toEqual([
        { enabled: false },
        { enabled: true },
      ]);
    });
    await user.click(draft);
    await user.click(screen.getByRole('button', { name: 'Save settings' }));

    if (firstCheck !== 'committed') {
      expect(await screen.findByRole('alert')).toHaveTextContent(
        firstCheck === 'unavailable' ? 'could not be checked' : 'does not match your submission',
      );
      expect(screen.getByText('Last confirmed preference: On.')).toBeVisible();
      expect(screen.getByText('Submitted preference: Off (not yet confirmed).')).toBeVisible();
      expect(draft).not.toBeChecked();
      await user.click(draft);
      await user.click(screen.getByRole('button', { name: 'Save settings' }));
      routes.push(saved);
      await user.click(screen.getByRole('button', { name: 'Check saved preference' }));
    }
    expect(await screen.findByText('You will no longer receive notification emails.')).toBeVisible();
    expect(screen.getByText('Last confirmed preference: Off.')).toBeVisible();
    expect(screen.queryByText(/not yet confirmed/)).not.toBeInTheDocument();
    if (firstCheck === 'committed') expect(draft).not.toBeChecked();
    else expect(draft).toBeChecked();
    expect(calls.filter(({ method }) => method === 'PATCH').map(({ body }) => body)).toEqual([{ enabled: false }]);
    expect(calls.filter(({ path }) => path === '/me')).toHaveLength(firstCheck === 'committed' ? 2 : 3);
  },
);
