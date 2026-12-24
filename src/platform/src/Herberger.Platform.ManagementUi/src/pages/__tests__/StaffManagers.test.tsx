import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

const rig = {
  id: '00000000-0000-0000-0000-0000000000s1',
  displayName: 'Garage rig',
  contactEmail: 'rig@example.net',
  status: 'active',
  registeredAt: '2026-01-01T10:00:00Z',
  revokedAt: null,
  lastSeenAt: null,
};

test.each([true, false])(
  'registering shows the secret once and reports clipboard progress (success: %s)',
  async (success) => {
    const calls = fakeApi([
      { path: '/me', body: administrator },
      { path: '/staff-managers', body: page([]) },
      {
        method: 'POST',
        path: '/staff-managers',
        status: 201,
        body: {
          ...rig,
          id: '00000000-0000-0000-0000-0000000000s2',
          displayName: 'Attic rig',
          secret: 'hm_secret-value',
        },
      },
    ]);
    // userEvent installs its own clipboard; replace it afterwards.
    const user = userEvent.setup();
    let finishCopy: (error?: Error) => void = () => {};
    const clipboard = new Promise<void>((resolve, reject) => {
      finishCopy = (error) => (error === undefined ? resolve() : reject(error));
    });
    const writeText = vi.fn().mockReturnValue(clipboard);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    renderApp('/staff-managers');

    await user.type(await screen.findByLabelText(/^Name/), 'Attic rig');
    await user.type(screen.getByLabelText(/^Contact email/), 'attic@example.net');
    await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));

    const dialog = await screen.findByRole('dialog', { name: 'Secret for Attic rig', hidden: true });
    expect(within(dialog).getByDisplayValue('hm_secret-value')).toBeInTheDocument();
    expect(dialog).toHaveTextContent('It is shown only once');
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
      displayName: 'Attic rig',
      contactEmail: 'attic@example.net',
    });

    const copy = within(dialog).getByRole('button', { name: 'Copy secret', hidden: true });
    await user.click(copy);
    expect(writeText).toHaveBeenCalledWith('hm_secret-value');
    expect(within(dialog).getByText('Copying secret…')).toBeInTheDocument();
    expect(copy).toBeDisabled();
    if (success) {
      finishCopy();
      expect(await within(dialog).findByText('Copied.')).toBeInTheDocument();
    } else {
      finishCopy(new Error('Clipboard denied'));
      expect(
        await within(dialog).findByText("Copying didn't work. Select the secret and copy it."),
      ).toBeInTheDocument();
    }
    expect(copy).toBeEnabled();

    await user.click(within(dialog).getByRole('button', { name: 'I have stored the secret', hidden: true }));
    expect(screen.queryByDisplayValue('hm_secret-value')).not.toBeInTheDocument();
    expect(await screen.findByRole('cell', { name: 'Attic rig' })).toBeInTheDocument();
  },
);

test('field errors appear next to their fields', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    {
      method: 'POST',
      path: '/staff-managers',
      status: 400,
      body: { title: 'Validation failed', status: 400, errors: { contactEmail: ['Enter a valid email address.'] } },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.type(await screen.findByLabelText(/^Name/), 'Rig');
  await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));
  expect(await screen.findByText('Enter a valid email address.')).toBeInTheDocument();
  expect(screen.getByLabelText(/^Contact email/)).toHaveAttribute('aria-invalid', 'true');
});

test('revoking needs confirmation that names the consequences', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    {
      method: 'POST',
      path: `/staff-managers/${rig.id}/revoke`,
      body: { ...rig, status: 'revoked', revokedAt: '2026-01-02T10:00:00Z' },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Revoke Garage rig' }));
  const dialog = await screen.findByRole('dialog', { name: 'Revoke Staff Manager', hidden: true });
  expect(dialog).toHaveTextContent('an email is queued for rig@example.net');
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Revoke', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent(
    'Garage rig is revoked. Its running jobs were stopped. The revocation email is queued; check Email deliveries for its status.',
  );
  expect(screen.getByRole('cell', { name: 'Revoked' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Revoke Garage rig' })).not.toBeInTheDocument();
});

test('a registration lists the jobs it claimed', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    {
      path: `/staff-managers/${rig.id}/attempts`,
      body: page([
        {
          id: 'a1',
          jobId: 'j1',
          jobKind: 'detection',
          attemptNumber: 2,
          claimedAt: '2026-01-01T11:00:00Z',
          progressPercent: 40,
          endedAt: '2026-01-01T11:10:00Z',
          result: 'expired',
          failureReason: 'no progress for 5 minutes',
        },
      ]),
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Show jobs of Garage rig' }));
  const dialog = await screen.findByRole('dialog', { name: 'Jobs of Garage rig', hidden: true });
  expect(await within(dialog).findByRole('cell', { name: 'Detection, attempt 2', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'Expired', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'no progress for 5 minutes', hidden: true })).toBeInTheDocument();
});
