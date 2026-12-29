import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { administrator, fakeApi, page, type FakeRoute } from '../../test/fakeApi';
import { renderApp } from '../../test/renderApp';

afterEach(() => vi.unstubAllGlobals());

const time = '2026-01-01T09:00:00Z';
const member = {
  id: 'member-a',
  displayName: 'Casey Coach',
  email: 'casey@example.org',
  status: 'active',
  isAdministrator: false,
  invitedAt: time,
  version: 1,
};
const team = { id: 'team-a', name: 'Home Team', archived: false, coachIds: [], createdAt: time, version: 1 };
const manager = {
  id: 'manager-a',
  displayName: 'Test Manager',
  contactEmail: 'manager@example.org',
  status: 'active',
  registeredAt: time,
};
const artifact = { id: 'artifact-a', kind: 'overlay-video', sizeBytes: 512, createdAt: time, version: 1 };
const video = {
  id: 'video-a',
  originalFileName: 'game.mp4',
  matchTitle: 'Home match',
  teamName: team.name,
  inspectionState: 'accepted',
  sizeBytes: 512,
  createdAt: time,
  version: 1,
};
const analysis = {
  id: 'analysis-a',
  videoFileName: 'game.mp4',
  matchTitle: video.matchTitle,
  teamName: team.name,
  requestedByName: member.displayName,
  stage: 'completed',
  stageChangedAt: time,
  artifacts: [artifact],
};
const cleanup = { id: 'cleanup-a', status: 'completed', discovering: false, totalObjects: 1, remainingObjects: 0 };
const delivery = {
  id: 'email-a',
  template: 'invitation',
  recipient: member.email,
  status: 'failed',
  attemptCount: 4,
  createdAt: time,
};

type User = ReturnType<typeof userEvent.setup>;
async function click(user: User, name: string) {
  await user.click(await screen.findByRole('button', { name }));
}
async function confirm(user: User, trigger: string, label: string, title = label) {
  await click(user, trigger);
  const dialog = screen.getByRole('dialog', { name: title, hidden: true });
  await user.click(within(dialog).getByRole('button', { name: label, hidden: true }));
}

interface Scenario {
  label: string;
  path: string;
  writes: [string, string | RegExp];
  reads: string | RegExp;
  routes: FakeRoute[];
  after: unknown;
  submit: (user: User) => Promise<void>;
  success: string;
}

const scenarios: Scenario[] = [
  {
    label: 'grant administrator access',
    path: '/members',
    writes: ['PATCH', '/members/member-a'],
    reads: '/members/member-a',
    routes: [{ path: '/members', body: page([member]) }],
    after: { ...member, isAdministrator: true, version: 2 },
    submit: (user) => click(user, 'Grant administrator access for Casey Coach'),
    success: 'Casey Coach now has administrator access.',
  },
  {
    label: 'remove administrator access',
    path: '/members',
    writes: ['PATCH', '/members/member-a'],
    reads: '/members/member-a',
    routes: [{ path: '/members', body: page([{ ...member, isAdministrator: true }]) }],
    after: { ...member, version: 2 },
    submit: (user) => confirm(user, 'Remove administrator access for Casey Coach', 'Remove administrator access'),
    success: 'Casey Coach no longer has administrator access.',
  },
  {
    label: 'revoke member',
    path: '/members',
    writes: ['POST', '/members/member-a/revoke'],
    reads: '/members/member-a',
    routes: [{ path: '/members', body: page([member]) }],
    after: { ...member, status: 'revoked', version: 2 },
    submit: (user) => confirm(user, 'Revoke access for Casey Coach', 'Revoke access'),
    success: 'Casey Coach’s access is revoked.',
  },
  {
    label: 'invite member again',
    path: '/members',
    writes: ['POST', '/members/member-a/reinvite'],
    reads: '/members/member-a',
    routes: [{ path: '/members', body: page([{ ...member, status: 'revoked' }]) }],
    after: { ...member, status: 'invited', version: 2 },
    submit: (user) => click(user, 'Invite again Casey Coach'),
    success: 'A new invitation to Casey Coach is on its way.',
  },
  {
    label: 'rename team',
    path: '/teams',
    writes: ['PATCH', '/teams/team-a'],
    reads: '/teams/team-a',
    routes: [{ path: '/teams', body: page([team]) }],
    after: { ...team, name: 'New Team', version: 2 },
    submit: async (user) => {
      await click(user, 'Rename Home Team');
      const dialog = within(screen.getByRole('dialog', { name: 'Rename Home Team', hidden: true }));
      const name = dialog.getByLabelText('New team name');
      await user.clear(name);
      await user.type(name, 'New Team');
      await user.click(dialog.getByRole('button', { name: 'Save name', hidden: true }));
    },
    success: 'The team is now called New Team.',
  },
  {
    label: 'save coaches',
    path: '/teams',
    writes: ['PUT', '/teams/team-a/coaches'],
    reads: '/teams/team-a',
    routes: [
      { path: '/teams', body: page([team]) },
      { path: '/members', body: page([member]) },
    ],
    after: { ...team, coachIds: [member.id], version: 2 },
    submit: async (user) => {
      await click(user, 'Edit coaches of Home Team');
      const dialog = within(screen.getByRole('dialog', { name: 'Coaches of Home Team', hidden: true }));
      await user.click(await dialog.findByLabelText(member.displayName));
      await user.click(dialog.getByRole('button', { name: 'Save coaches', hidden: true }));
    },
    success: 'The coaches of Home Team are saved.',
  },
  {
    label: 'archive team',
    path: '/teams',
    writes: ['POST', '/teams/team-a/archive'],
    reads: '/teams/team-a',
    routes: [{ path: '/teams', body: page([team]) }],
    after: { ...team, archived: true, version: 2 },
    submit: (user) => confirm(user, 'Archive team Home Team', 'Archive team'),
    success: 'Home Team is archived.',
  },
  {
    label: 'revoke Staff Manager',
    path: '/staff-managers',
    writes: ['POST', '/staff-managers/manager-a/revoke'],
    reads: '/staff-managers/manager-a',
    routes: [{ path: '/staff-managers', body: page([manager]) }],
    after: { ...manager, status: 'revoked', settlementStatus: 'completed' },
    submit: (user) => confirm(user, 'Revoke Test Manager', 'Revoke', 'Revoke Staff Manager'),
    success: 'Test Manager is revoked.',
  },
  {
    label: 'save notification settings',
    path: '/settings',
    writes: ['PATCH', '/me/notification-settings'],
    reads: '/me',
    routes: [],
    after: { ...administrator, notificationEmailsEnabled: false },
    submit: async (user) => {
      await user.click(await screen.findByRole('checkbox'));
      await click(user, 'Save settings');
    },
    success: 'You will no longer receive notification emails.',
  },
  {
    label: 'delete video',
    path: '/media',
    writes: ['DELETE', '/videos/video-a'],
    reads: '/videos/video-a/deletion',
    routes: [
      { path: '/videos', body: page([video]) },
      { path: '/media-deletions/cleanup-a', body: cleanup },
    ],
    after: cleanup,
    submit: (user) => confirm(user, 'Delete video game.mp4 of Home match', 'Delete video'),
    success: 'game.mp4 is hidden from coaches.',
  },
  {
    label: 'delete artifact',
    path: '/analyses',
    writes: ['DELETE', '/artifacts/artifact-a'],
    reads: '/artifacts/artifact-a/deletion',
    routes: [
      { path: '/analyses', body: page([analysis]) },
      { path: '/media-deletions/cleanup-a', body: cleanup },
    ],
    after: cleanup,
    submit: (user) => confirm(user, 'Delete overlay video of game.mp4', 'Delete results'),
    success: 'Overlay video of game.mp4 is hidden from coaches.',
  },
  {
    label: 'retry email',
    path: '/email-deliveries',
    writes: ['POST', /^\/email-deliveries\/email-a\/retry\?operationId=/],
    reads: /^\/email-deliveries\/email-a\/retries\//,
    routes: [{ path: '/email-deliveries', body: page([delivery]) }],
    after: { status: 'queued' },
    submit: (user) => click(user, 'Retry email to casey@example.org'),
    success: 'The email retry for casey@example.org is queued.',
  },
];

test.each(scenarios.flatMap((scenario) => [true, false].map((available) => ({ ...scenario, available }))))(
  '$label: a lost response uses only the exact read first (available: $available)',
  async ({ path, writes, reads, routes, after, submit, success, available }) => {
    let committed = false;
    let confirmingPath = '';
    const calls = fakeApi([
      { path: '/me', body: administrator },
      ...routes,
      {
        method: writes[0],
        path: writes[1],
        reply: () => {
          committed = true;
          throw new TypeError('Response lost after commit');
        },
      },
      {
        path: reads,
        reply: (call) => {
          if (reads === '/me' && !committed) {
            return administrator;
          }
          expect(committed).toBe(true);
          confirmingPath = call.path;
          if (!available) {
            throw new TypeError('Confirming read unavailable');
          }
          return after;
        },
      },
    ]);
    const user = userEvent.setup();
    renderApp(path);
    await submit(user);
    if (available) {
      await vi.waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(success));
    } else {
      await vi.waitFor(() =>
        expect(document.querySelector('.notice-error')).toHaveTextContent('The record could not be checked.'),
      );
    }
    const mutation = calls.findIndex((call) => call.method !== 'GET');
    expect(calls.filter((call) => call.method !== 'GET')).toHaveLength(1);
    expect(confirmingPath).not.toBe('');
    expect(calls[mutation + 1]).toMatchObject({ method: 'GET', path: confirmingPath });
    if (reads instanceof RegExp) {
      expect(confirmingPath.split('/').at(-1)).toBe(calls[mutation]?.path.split('operationId=')[1]);
    }
    if (!available) {
      expect(calls.slice(mutation + 1)).toHaveLength(1);
    }
  },
);

test('a missing cleanup receipt is not reported as an unavailable receipt or a confirmed deletion', async () => {
  const calls = fakeApi([
    { path: '/me', body: administrator },
    { path: '/videos', body: page([video]) },
    {
      method: 'DELETE',
      path: '/videos/video-a',
      reply: () => {
        throw new TypeError('Response lost');
      },
    },
    { path: '/videos/video-a/deletion', status: 404, body: { title: 'Not found' } },
  ]);
  renderApp('/media');
  await confirm(userEvent.setup(), 'Delete video game.mp4 of Home match', 'Delete video');
  expect(await screen.findByText(/No matching record was found/)).toBeVisible();
  expect(screen.getByRole('cell', { name: 'game.mp4' })).toBeVisible();
  expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
});
