import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import type { EmailDelivery, ManagedAnalysis, ManagedVideo } from '../src/api/types';
import { administrator, coach } from './environment';

/** Presses Tab until the target has focus, proving it is reachable with the keyboard alone. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  for (let presses = 0; presses < 60; presses++) {
    if (await target.evaluate((element) => element === document.activeElement)) {
      return;
    }
    await page.keyboard.press('Tab');
  }
  throw new Error('The element could not be reached with Tab.');
}

async function keyboardFill(page: Page, field: Locator, value: string): Promise<void> {
  await tabTo(page, field);
  await page.keyboard.type(value);
}

async function keyboardPress(page: Page, button: Locator): Promise<void> {
  await tabTo(page, button);
  await page.keyboard.press('Enter');
}

async function signIn(page: Page, email: string, password: string): Promise<void> {
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL((url) => url.pathname !== '/sign-in');
}

async function expectAccessible(page: Page): Promise<void> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  expect(results.violations, results.violations.map((v) => `${v.id}: ${v.help}`).join('\n')).toEqual([]);
}

async function expectFeedback(page: Page, message: string): Promise<void> {
  await expect(page.getByRole('status')).toHaveText(message);
  await expectAccessible(page);
}

async function confirmByKeyboard(page: Page, title: string, button = title): Promise<void> {
  const dialog = page.getByRole('dialog', { name: title });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, dialog.getByRole('button', { name: button }));
  await expect(dialog).toBeHidden();
}

test('an administrator signs in, invites, assigns, archives and revokes using only the keyboard', async ({ page }) => {
  const suffix = randomUUID().slice(0, 8);
  const memberEmail = `erin.${suffix}@e2e.example.org`;
  const memberName = `Erin ${suffix}`;
  const teamName = `U15 ${suffix}`;

  await page.goto('/sign-in');
  await keyboardFill(page, page.getByLabel('Email address'), administrator.email);
  await keyboardFill(page, page.getByLabel('Password'), administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();

  // On a fresh page the skip link is the first stop, and it moves focus to the main content.
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('main')).toBeFocused();

  await keyboardFill(page, page.getByLabel('Email address'), memberEmail);
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), memberName);
  await keyboardPress(page, page.getByRole('button', { name: 'Send invitation' }));
  await expect(page.getByRole('status')).toHaveText(
    `Invitation queued for ${memberEmail}. Check Email deliveries for its status.`,
  );

  await keyboardPress(page, page.getByRole('link', { name: 'Teams' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Teams' })).toBeVisible();
  await keyboardFill(page, page.getByLabel('Team name'), teamName);
  await keyboardPress(page, page.getByRole('button', { name: 'Create team' }));
  await expect(page.getByRole('status')).toHaveText(`${teamName} is created.`);

  await keyboardPress(page, page.getByRole('button', { name: `Edit coaches of ${teamName}` }));
  const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
  await tabTo(page, coaches.getByLabel(coach.displayName));
  await page.keyboard.press('Space');
  await keyboardPress(page, coaches.getByRole('button', { name: 'Save coaches' }));
  await expect(page.getByRole('status')).toHaveText(`The coaches of ${teamName} are saved.`);
  await expect(page.getByRole('row', { name: new RegExp(teamName) })).toContainText(coach.displayName);

  await keyboardPress(page, page.getByRole('button', { name: `Rename ${teamName}` }));
  const rename = page.getByRole('dialog', { name: `Rename ${teamName}` });
  await expect(rename).toBeVisible();
  await expectAccessible(page);
  const newName = `${teamName} A`;
  await tabTo(page, rename.getByLabel('New team name'));
  await page.keyboard.press('End');
  await page.keyboard.type(' A');
  await keyboardPress(page, rename.getByRole('button', { name: 'Save name' }));
  await expectFeedback(page, `The team is now called ${newName}.`);

  await keyboardPress(page, page.getByRole('button', { name: `Archive team ${newName}` }));
  const archive = page.getByRole('dialog', { name: 'Archive team' });
  await expect(archive.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, archive.getByRole('button', { name: 'Archive team' }));
  await expect(page.getByRole('status')).toHaveText(`${newName} is archived.`);

  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('button', { name: `Revoke access for ${memberName}` }));
  const revoke = page.getByRole('dialog', { name: 'Revoke access' });
  await expect(revoke.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, revoke.getByRole('button', { name: 'Revoke access' }));
  await expect(page.getByRole('status')).toHaveText(`${memberName}’s access is revoked.`);
  await keyboardPress(page, page.getByRole('button', { name: `Invite again ${memberName}` }));
  await expectFeedback(page, `A new invitation to ${memberName} is queued. Check Email deliveries for its status.`);
});

test('administrator access and notification preferences can be changed by keyboard', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: `Grant administrator access for ${coach.displayName}` }));
  await expectFeedback(page, `${coach.displayName} now has administrator access.`);
  await keyboardPress(page, page.getByRole('button', { name: `Remove administrator access for ${coach.displayName}` }));
  await expectFeedback(page, `${coach.displayName} no longer has administrator access.`);

  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  const notifications = page.getByRole('checkbox', { name: 'Send me notification emails' });
  const originallyEnabled = await notifications.isChecked();
  for (const enabled of [!originallyEnabled, originallyEnabled]) {
    await tabTo(page, notifications);
    await page.keyboard.press('Space');
    await keyboardPress(page, page.getByRole('button', { name: 'Save settings' }));
    await expect(notifications).toBeChecked({ checked: enabled });
    await expectFeedback(
      page,
      enabled ? 'You will receive notification emails.' : 'You will no longer receive notification emails.',
    );
  }
});

test('a Staff Manager can be registered, inspected and revoked by keyboard', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  const suffix = randomUUID().slice(0, 8);
  const manager = `Garage ${suffix}`;
  const contact = `garage.${suffix}@smtp-unavailable.example.org`;
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), manager);
  await keyboardFill(page, page.getByLabel('Contact email'), contact);
  await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
  const secret = page.getByRole('dialog', { name: `Secret for ${manager}` });
  await expect(secret.getByRole('button', { name: 'Copy secret' })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, secret.getByRole('button', { name: 'Copy secret' }));
  await expect(secret.getByText('Copied.', { exact: true })).toBeVisible();
  await expectAccessible(page);
  await keyboardPress(page, secret.getByRole('button', { name: 'I have stored the secret' }));
  await expectFeedback(page, `${manager} is registered. Copy its secret now.`);

  await keyboardPress(page, page.getByRole('button', { name: `Show jobs of ${manager}` }));
  const jobs = page.getByRole('dialog', { name: `Jobs of ${manager}` });
  await expect(jobs).toBeVisible();
  await expectAccessible(page);
  await page.keyboard.press('Escape');
  await expect(jobs).toBeHidden();

  await keyboardPress(page, page.getByRole('button', { name: `Revoke ${manager}` }));
  await confirmByKeyboard(page, 'Revoke Staff Manager', 'Revoke');
  await expectFeedback(
    page,
    `${manager} is revoked. Its running jobs were stopped. The revocation email is queued; check Email deliveries for its status.`,
  );
  await expect
    .poll(async () => {
      const response = await page.request.get('/api/management/v1/email-deliveries?status=queued');
      expect(response.ok()).toBe(true);
      const { items } = (await response.json()) as { items: EmailDelivery[] };
      return items.find((delivery) => delivery.recipient === contact)?.lastError;
    })
    .toContain('(451)');
  await keyboardPress(page, page.getByRole('link', { name: 'Email deliveries' }));
  await page.getByLabel('Show').selectOption('queued');
  await expect(page.getByRole('row').filter({ hasText: contact }).getByRole('cell', { name: 'Queued' })).toBeVisible();
});

test('video and results deletion and failed email retry can be operated by keyboard', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  // Use deterministic rows for states that otherwise depend on Staff processing and a failing mail relay.
  const createdAt = '2026-01-01T12:00:00Z';
  const video: ManagedVideo = {
    id: randomUUID(),
    matchId: randomUUID(),
    matchTitle: 'Home game',
    teamName: 'U17',
    originalFileName: 'match.mp4',
    inspectionState: 'accepted',
    sizeBytes: 12000,
    createdAt,
    version: 3,
  };
  const artifact = { id: randomUUID(), kind: 'overlay-video', sizeBytes: 10000, createdAt, version: 2 };
  const analysis: ManagedAnalysis = {
    id: randomUUID(),
    videoId: video.id,
    videoFileName: video.originalFileName,
    matchId: video.matchId,
    matchTitle: video.matchTitle,
    teamName: video.teamName,
    requestedByName: coach.displayName,
    stage: 'completed',
    stageChangedAt: createdAt,
    createdAt,
    artifacts: [artifact],
  };
  const email: EmailDelivery = {
    id: randomUUID(),
    recipient: 'unreachable@e2e.example.org',
    template: 'invitation',
    status: 'failed',
    attemptCount: 3,
    lastError: 'The email relay is unavailable.',
    createdAt,
  };
  let videoDeleted = false;
  let artifactDeleted = false;
  const artifactDeletion = { id: randomUUID(), complete: true };
  const videoDeletion = { id: randomUUID(), complete: false };
  for (const deletion of [artifactDeletion, videoDeletion]) {
    await page.route(`**/api/management/v1/media-deletions/${deletion.id}`, (route) =>
      route.fulfill({ json: deletion }),
    );
  }
  await page.route('**/api/management/v1/videos?*', (route) =>
    route.fulfill({ json: { items: videoDeleted ? [] : [video], nextCursor: null } }),
  );
  await page.route('**/api/management/v1/analyses?*', (route) =>
    route.fulfill({
      json: {
        items: videoDeleted ? [] : [{ ...analysis, artifacts: artifactDeleted ? [] : [artifact] }],
        nextCursor: null,
      },
    }),
  );
  await page.route(`**/api/management/v1/artifacts/${artifact.id}`, async (route) => {
    expect(route.request().method()).toBe('DELETE');
    expect(route.request().headers()['if-match']).toBe(`"${artifact.version}"`);
    artifactDeleted = true;
    await route.fulfill({ status: 202, json: { ...artifactDeletion, complete: false } });
  });
  await page.route(`**/api/management/v1/videos/${video.id}`, async (route) => {
    expect(route.request().method()).toBe('DELETE');
    expect(route.request().headers()['if-match']).toBe(`"${video.version}"`);
    videoDeleted = true;
    await route.fulfill({ status: 202, json: videoDeletion });
  });
  let emailStatus = 'failed';
  await page.route('**/api/management/v1/email-deliveries?*', (route) =>
    route.fulfill({ json: { items: emailStatus === 'failed' ? [email] : [], nextCursor: null } }),
  );
  await page.route(`**/api/management/v1/email-deliveries/${email.id}`, (route) =>
    route.fulfill({ json: { ...email, status: emailStatus } }),
  );
  let retryAttempts = 0;
  await page.route(`**/api/management/v1/email-deliveries/${email.id}/retry`, async (route) => {
    expect(route.request().method()).toBe('POST');
    if (++retryAttempts === 1) {
      await route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        json: { title: 'Unavailable', status: 503, detail: 'Email retry is unavailable. Try again.' },
      });
    } else {
      emailStatus = 'queued';
      await route.fulfill({ status: 202 });
    }
  });

  await keyboardPress(page, page.getByRole('link', { name: 'Media' }));
  await keyboardPress(page, page.getByRole('button', { name: 'Delete overlay video of match.mp4' }));
  await confirmByKeyboard(page, 'Delete results');
  await expectFeedback(page, 'Deleted the overlay video of match.mp4.');
  await expect(page.getByRole('button', { name: 'Delete overlay video of match.mp4' })).toHaveCount(0);
  await keyboardPress(page, page.getByRole('button', { name: 'Delete video match.mp4 of Home game' }));
  await confirmByKeyboard(page, 'Delete video');
  const queued = page.getByText('match.mp4 is hidden. Storage removal is queued.');
  await expect(queued).toBeVisible();
  await expect(page.getByRole('button', { name: 'Delete video match.mp4 of Home game' })).toHaveCount(0);

  await keyboardPress(page, page.getByRole('link', { name: 'Email deliveries' }));
  await expect(queued).toBeVisible();
  videoDeletion.complete = true;
  await expectFeedback(page, 'match.mp4 is deleted.');
  await expect(queued).toHaveCount(0);
  const retry = page.getByRole('button', { name: `Retry email to ${email.recipient}` });
  await keyboardPress(page, retry);
  await expect(page.getByRole('alert')).toHaveText('Email retry is unavailable. Try again.');
  await expectAccessible(page);
  await keyboardPress(page, retry);
  await expect(page.getByText(`The email to ${email.recipient} is queued for another attempt.`)).toBeVisible();
  await expect(retry).toHaveCount(0);
  emailStatus = 'sent';
  await expectFeedback(page, `The email to ${email.recipient} was sent.`);
});

test('every page has no WCAG 2.2 AA violations', async ({ page }) => {
  for (const path of ['/sign-in', '/recovery', '/recovery/unknown-token', '/invitations/unknown-token']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expectAccessible(page);
  }

  await signIn(page, administrator.email, administrator.password);
  for (const [path, title] of [
    ['/members', 'Members'],
    ['/teams', 'Teams'],
    ['/media', 'Media'],
    ['/analyses', 'Processing status'],
    ['/staff-managers', 'Staff Managers'],
    ['/email-deliveries', 'Email deliveries'],
    ['/access-denials', 'Access denials'],
    ['/settings', 'Settings'],
  ] as const) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
    await expect(page).toHaveTitle(`${title} – Herberger club administration`);
    await expectAccessible(page);
  }

  await page.goto('/members');
  await page.getByRole('button', { name: 'Revoke access for Casey Coach' }).click();
  await expect(page.getByRole('dialog', { name: 'Revoke access' })).toBeVisible();
  await expectAccessible(page);
});

test('there are no coaching screens, and a coach is told whom to ask', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  const navigation = page.getByRole('navigation', { name: 'Administration' });
  await expect(navigation.getByRole('link')).toHaveText([
    'Members',
    'Teams',
    'Media',
    'Processing',
    'Staff Managers',
    'Email deliveries',
    'Access denials',
    'Settings',
  ]);
  for (const path of ['/matches', '/videos', '/analysis', '/presentation']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  }

  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, coach.email, coach.password);
  await expect(page.getByRole('heading', { level: 1, name: 'No permission' })).toBeVisible();
  await expect(page.getByText(/one of the club’s administrators/)).toBeVisible();
  await expectAccessible(page);
});
