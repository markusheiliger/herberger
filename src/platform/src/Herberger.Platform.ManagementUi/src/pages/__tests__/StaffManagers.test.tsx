import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const rig = {
  id: '00000000-0000-4000-8000-000000000001' as const,
  displayName: 'Garage rig',
  contactEmail: 'rig@example.net',
  status: 'active',
  registeredAt: '2026-01-01T10:00:00Z',
  revokedAt: null,
  lastSeenAt: null,
  settlementStatus: null,
};

test('registering shows the secret once with a copy button', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    {
      method: 'POST',
      path: '/staff-managers',
      status: 201,
      body: { ...rig, id: '00000000-0000-0000-0000-0000000000s2', displayName: 'Attic rig', secret: 'hm_secret-value' },
    },
  ]);
  // userEvent installs its own clipboard; replace it afterwards.
  const user = userEvent.setup();
  let release: () => void = () => undefined;
  const delay = new Promise<void>((resolve) => {
    release = resolve;
  });
  const writeText = vi.fn().mockReturnValue(delay);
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
    registrationId: expect.stringMatching(/^[0-9a-f-]{36}$/),
  });

  await user.click(within(dialog).getByRole('button', { name: 'Copy secret', hidden: true }));
  expect(writeText).toHaveBeenCalledWith('hm_secret-value');
  const copying = within(dialog).getByRole('button', { name: 'Copying…', hidden: true });
  expect(copying).toHaveAttribute('aria-busy', 'true');
  expect(copying).toHaveAttribute('aria-disabled', 'true');
  await user.click(copying);
  expect(writeText).toHaveBeenCalledTimes(1);
  release();
  expect(await within(dialog).findByText('Copied.')).toBeInTheDocument();

  await user.click(within(dialog).getByRole('button', { name: 'I have stored the secret', hidden: true }));
  expect(screen.queryByDisplayValue('hm_secret-value')).not.toBeInTheDocument();
  expect(await screen.findByRole('cell', { name: 'Attic rig' })).toBeInTheDocument();
});

test('a disconnected registration checks the exact ID without submitting again', async () => {
  vi.spyOn(crypto, 'randomUUID').mockReturnValue(rig.id);
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    { method: 'POST', path: '/staff-managers', disconnect: true },
    { path: `/staff-managers/${rig.id}`, body: rig },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.type(await screen.findByLabelText(/^Name/), rig.displayName);
  await user.type(screen.getByLabelText(/^Contact email/), rig.contactEmail);
  await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));

  expect(await screen.findByText(/secret could not be recovered/i)).toBeInTheDocument();
  expect(calls.filter((c) => c.method === 'POST')).toHaveLength(1);
  expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ registrationId: rig.id });
  expect(calls.some((c) => c.method === 'GET' && c.path === `/staff-managers/${rig.id}`)).toBe(true);
  expect(await screen.findByRole('cell', { name: rig.displayName })).toBeInTheDocument();
});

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
      body: { ...rig, status: 'revoked', revokedAt: '2026-01-02T10:00:00Z', settlementStatus: 'pending' },
    },
    { path: `/staff-managers/${rig.id}`, body: { ...rig, status: 'revoked', settlementStatus: 'completed' } },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Revoke Garage rig' }));
  const dialog = await screen.findByRole('dialog', { name: 'Revoke Staff Manager', hidden: true });
  expect(dialog).toHaveTextContent('rig@example.net');
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Revoke Staff Manager', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent('Garage rig is revoked.');
  expect(screen.getByRole('cell', { name: 'Revoked' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Revoke Garage rig' })).not.toBeInTheDocument();
  expect(screen.getByText('Settlement pending')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Check settlement for Garage rig' }));
  expect(await screen.findByText('Settlement completed')).toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent('Garage rig: Settlement completed.');
});

test('a registration lists the jobs it claimed', async () => {
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([rig]) },
    {
      path: `/staff-managers/${rig.id}/attempts`,
      body: page([
        {
          attemptId: 'a1',
          jobId: 'j1',
          kind: 'detection',
          attemptNumber: 2,
          claimedAt: '2026-01-01T11:00:00Z',
          progressPercent: 40,
          endedAt: '2026-01-01T11:10:00Z',
          result: 'expired',
          failureReason: 'no progress for 5 minutes',
          traceId: '11111111111111111111111111111111',
          hasLog: true,
        },
      ]),
    },
    { path: '/job-attempts/a1/log', body: 'worker output', headers: { 'Content-Type': 'text/plain' } },
    {
      path: '/job-attempts/a1/history',
      body: {
        traceId: '11111111111111111111111111111111',
        progress: { count: 3, firstAt: '2026-01-01T11:03:00Z', lastAt: '2026-01-01T11:05:00Z', lastPercent: 40 },
        events: [{ kind: 'claimed', occurredAt: '2026-01-01T11:00:00Z', detail: null }],
        rejections: [
          {
            errorType: 'https://herberger.app/problems/conflict',
            count: 2,
            firstAt: '2026-01-01T11:01:00Z',
            lastAt: '2026-01-01T11:02:00Z',
          },
        ],
        nextCursor: 'next',
      },
    },
    {
      path: /\/job-attempts\/a1\/history.*cursor=next/,
      body: {
        traceId: '11111111111111111111111111111111',
        progress: { count: 3 },
        events: [{ kind: 'expired', occurredAt: '2026-01-01T11:10:00Z', detail: null }],
        rejections: [],
        nextCursor: null,
      },
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.click(await screen.findByRole('button', { name: 'Show jobs of Garage rig' }));
  const dialog = await screen.findByRole('dialog', { name: 'Jobs of Garage rig', hidden: true });
  expect(await within(dialog).findByRole('cell', { name: 'Detection, attempt 2', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'Expired', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByRole('cell', { name: 'no progress for 5 minutes', hidden: true })).toBeInTheDocument();
  expect(within(dialog).getByText('11111111111111111111111111111111')).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: /View log/, hidden: true }));
  expect(await within(dialog).findByText(/worker output/)).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: /History/, hidden: true }));
  expect(await within(dialog).findByText(/3 progress reports/)).toBeInTheDocument();
  expect(within(dialog).getByText(/conflict.*2 rejections/)).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Load more events', hidden: true }));
  expect(await within(dialog).findByText(/Claim expired/)).toBeInTheDocument();
});
