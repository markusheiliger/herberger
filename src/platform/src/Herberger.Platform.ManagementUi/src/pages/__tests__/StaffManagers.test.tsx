import { act, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, deferred, fakeApi, page } from '../../test/fakeApi';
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
  const clipboard = deferred();
  const writeText = vi.fn().mockReturnValue(clipboard.promise);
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

  test('the introduction separates available work details from claimed-job inputs', async () => {
    fakeApi([
      { path: '/me', body: administrator },
      { path: '/staff-managers', body: page([]) },
    ]);
    renderApp('/staff-managers');
    const introduction = await screen.findByText(
      /Trusted contributors run a Staff Manager program to claim jobs for the club\. Staff Containers do the processing\./,
    );
    expect(introduction).toHaveTextContent(
      'Before claiming work, Staff Managers see only limited details about available jobs: the job ID, kind, resource needs and next attempt number.',
    );
    expect(introduction).toHaveTextContent('A Staff Container can access only the inputs for its claimed job.');
    expect(introduction).toHaveTextContent('Staff cannot browse members, teams or unrelated club data.');
  });

  await user.click(within(dialog).getByRole('button', { name: 'Copy secret', hidden: true }));
  expect(writeText).toHaveBeenCalledWith('hm_secret-value');
  expect(within(dialog).getByRole('button', { name: 'Copying…', hidden: true })).toHaveAttribute('aria-busy', 'true');

  await user.click(within(dialog).getByRole('button', { name: 'I have stored the secret', hidden: true }));
  expect(screen.queryByDisplayValue('hm_secret-value')).not.toBeInTheDocument();
  clipboard.resolve();
  expect(await screen.findByText('Copied the secret for Attic rig.')).toBeVisible();
  expect(await screen.findByRole('cell', { name: 'Attic rig' })).toBeInTheDocument();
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

test('a lost response checks the exact registration without resubmitting or showing a secret', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([]) },
    {
      method: 'POST',
      path: '/staff-managers',
      reply: () => {
        throw new TypeError('Connection lost');
      },
    },
    {
      path: /^\/staff-managers\/[0-9a-f-]+$/,
      reply: ({ path }) => ({ ...rig, id: path.split('/').at(-1) }),
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  await user.type(await screen.findByLabelText(/^Name/), 'Garage rig');
  await user.type(screen.getByLabelText(/^Contact email/), 'rig@example.net');
  await user.click(screen.getByRole('button', { name: 'Register Staff Manager' }));

  expect(await screen.findByText(/its secret cannot be recovered/)).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  const posts = calls.filter((c) => c.method === 'POST');
  expect(posts).toHaveLength(1);
  const body = posts[0]?.body as { registrationId: string };
  expect(calls.some(({ path, method }) => method === 'GET' && path === `/staff-managers/${body.registrationId}`)).toBe(
    true,
  );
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
  expect(dialog).toHaveTextContent('queues an email to rig@example.net');
  expect(calls.some((c) => c.method === 'POST')).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Revoke', hidden: true }));

  expect(await screen.findByRole('status')).toHaveTextContent('Garage rig is revoked.');
  expect(screen.getByRole('cell', { name: 'Revoked' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Revoke Garage rig' })).not.toBeInTheDocument();
  expect(screen.getByRole('cell', { name: 'Closing open attempts' })).toBeInTheDocument();
  const check = screen.getByRole('button', { name: 'Check settlement' });
  for (let i = 0; i < 20 && document.activeElement !== check; i++) {
    await user.tab();
  }
  expect(check).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(await screen.findByText('Settlement complete')).toHaveFocus();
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

test('only submitted settlement checks are busy and overlapping results identify their managers', async () => {
  const held = deferred();
  const first = { ...rig, status: 'revoked', settlementStatus: 'pending' };
  const second = { ...first, id: 'attic', displayName: 'Attic rig' };
  const third = { ...first, id: 'shed', displayName: 'Shed rig' };
  fakeApi([
    { path: '/me', body: administrator },
    { path: '/staff-managers', body: page([first, second, third]) },
    { path: `/staff-managers/${first.id}`, body: { ...first, settlementStatus: 'completed' }, delay: held.promise },
    {
      path: `/staff-managers/${second.id}`,
      status: 503,
      body: { title: 'Try checking settlement again.' },
      delay: held.promise,
    },
  ]);
  const user = userEvent.setup();
  renderApp('/staff-managers');
  const row = (name: string) => within(screen.getByRole('row', { name: new RegExp(name) }));
  const check = (name: string) => row(name).getByRole('button', { name: 'Check settlement' });
  await screen.findByRole('cell', { name: first.displayName });
  await user.click(check(first.displayName));
  expect(check(second.displayName)).toHaveAttribute('aria-busy', 'false');
  await user.click(check(second.displayName));
  for (const { displayName } of [first, second]) {
    expect(row(displayName).getByRole('button', { name: 'Checking…' })).toHaveAttribute('aria-busy', 'true');
  }
  expect(check(third.displayName)).toHaveAttribute('aria-busy', 'false');
  await act(async () => held.resolve());
  expect(screen.getByRole('status')).toHaveTextContent('Garage rig: Settlement complete.');
  expect(screen.getByRole('alert')).toHaveTextContent('Check settlement for Attic rig: Try checking settlement again.');
});
