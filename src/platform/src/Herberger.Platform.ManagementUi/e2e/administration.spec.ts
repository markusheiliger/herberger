import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { administrator, coach, fixtureDelivery, fixtureJob, fixtureVideo, keyboardMember } from './environment';
import { waitForLink } from './smtp-capture';
import { claimJob, finishJob, uploadArtifact } from './staff-fixtures';

/** Presses Tab until the target has focus, proving it is reachable with the keyboard alone. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  for (let presses = 0; presses < 60; presses++) {
    if (await target.evaluate((element) => element === document.activeElement, undefined, { timeout: 5000 })) {
      return;
    }
    await page.keyboard.press('Tab');
  }
  throw new Error('The element could not be reached with Tab.');
}

async function keyboardFill(page: Page, field: Locator, value: string): Promise<void> {
  await tabTo(page, field);
  await page.keyboard.press('ControlOrMeta+a');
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

async function enterAdministrationPage(page: Page, path: string, title: string): Promise<void> {
  const [request] = await Promise.all([
    page.waitForRequest(
      (request) => request.method() === 'GET' && new URL(request.url()).pathname === '/api/management/v1/me',
    ),
    page.goto(path),
  ]);
  const response = await request.response();
  const result = response === null ? (request.failure()?.errorText ?? 'no response') : `HTTP ${response.status()}`;
  expect(response?.status(), `Session check on direct entry to ${path}: ${result}`).toBe(200);
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeFocused();
}

test('an administrator completes the administration walkthrough using only the keyboard', async ({ page, request }) => {
  const memberEmail = 'erin@e2e.example.org';
  const teamName = 'U15 Girls';

  await page.goto('/sign-in');
  await keyboardFill(page, page.getByLabel('Email address'), administrator.email);
  await keyboardFill(page, page.getByLabel('Password'), administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();

  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeFocused();

  await keyboardFill(page, page.getByLabel('Email address'), memberEmail);
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Erin Example');
  await keyboardPress(page, page.getByRole('button', { name: 'Send invitation' }));
  await expect(page.getByRole('status')).toHaveText(`Invitation sent to ${memberEmail}.`);

  await keyboardPress(page, page.getByRole('button', { name: 'Grant administrator access for Erin Example' }));
  await expect(page.getByRole('status')).toHaveText('Erin Example now has administrator access.');
  await keyboardPress(page, page.getByRole('button', { name: 'Remove administrator access for Erin Example' }));
  const demotion = page.getByRole('dialog', { name: 'Remove administrator access' });
  await keyboardPress(page, demotion.getByRole('button', { name: 'Remove administrator access' }));
  await expect(page.getByRole('status')).toHaveText('Erin Example no longer has administrator access.');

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
  await expect(page.getByRole('row', { name: new RegExp(teamName) })).toContainText('1 assigned');

  await keyboardPress(page, page.getByRole('button', { name: `Rename ${teamName}` }));
  await keyboardFill(page, page.getByLabel('New team name'), 'U16 Girls');
  await keyboardPress(page, page.getByRole('button', { name: 'Save name' }));
  await expect(page.getByRole('status')).toHaveText('The team is now called U16 Girls.');
  await keyboardPress(page, page.getByRole('button', { name: 'Archive team U16 Girls' }));
  const archive = page.getByRole('dialog', { name: 'Archive team' });
  await expect(archive.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, archive.getByRole('button', { name: 'Archive team' }));
  await expect(page.getByRole('status')).toHaveText('U16 Girls is archived.');

  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('button', { name: 'Revoke access for Erin Example' }));
  const revoke = page.getByRole('dialog', { name: 'Revoke access' });
  await expect(revoke.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, revoke.getByRole('button', { name: 'Revoke access' }));
  await expect(page.getByRole('status')).toHaveText('Erin Example’s access is revoked.');
  await keyboardPress(page, page.getByRole('button', { name: 'Invite again Erin Example' }));
  await expect(page.getByRole('status')).toHaveText('A new invitation to Erin Example is on its way.');

  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Training Manager');
  await keyboardFill(page, page.getByLabel('Contact email'), 'manager@e2e.example.org');
  await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
  const secret = await page.getByLabel('Secret', { exact: true }).inputValue();
  await keyboardPress(page, page.getByRole('button', { name: 'I have stored the secret' }));
  const jobCredential = await claimJob(request, secret, fixtureJob);
  const log = 'Detection worker started.';
  await uploadArtifact(request, jobCredential, 'job-log', 'worker.log', 'text/plain', log);
  await keyboardPress(page, page.getByRole('button', { name: 'Show jobs of Training Manager' }));
  const attempts = page.getByRole('dialog', { name: 'Jobs of Training Manager' });
  await keyboardPress(page, attempts.getByRole('button', { name: 'View log' }));
  await expect(attempts.getByRole('region', { name: 'Job log' })).toContainText(log);
  await keyboardPress(page, attempts.getByRole('button', { name: 'History' }));
  await expect(attempts.getByRole('region', { name: 'Attempt history' })).toContainText('Upload completed');
  await expectAccessible(page);
  await keyboardPress(page, attempts.getByRole('button', { name: 'Close' }));
  const resultUpload = await uploadArtifact(
    request,
    jobCredential,
    'detection-results',
    'results.json',
    'application/json',
    '{"players":[]}',
  );
  await finishJob(request, jobCredential, resultUpload);
  await keyboardPress(page, page.getByRole('button', { name: 'Revoke Training Manager' }));
  const manager = page.getByRole('dialog', { name: 'Revoke Staff Manager' });
  await keyboardPress(page, manager.getByRole('button', { name: 'Revoke Staff Manager' }));
  await expect(page.getByRole('status')).toContainText('Training Manager is revoked.');
  await keyboardPress(page, page.getByRole('button', { name: 'Check settlement for Training Manager' }));
  await expect(page.getByRole('row', { name: /Training Manager/ })).toContainText(/Settlement (pending|completed)/);

  await keyboardPress(page, page.getByRole('link', { name: 'Processing' }));
  const analysis = page.getByRole('row').filter({ hasText: fixtureVideo });
  await expect(analysis).toContainText('Completed');
  const deleteResults = analysis.getByRole('button', { name: `Delete detection results of ${fixtureVideo}` });
  await keyboardPress(page, deleteResults);
  const results = page.getByRole('dialog', { name: 'Delete results' });
  await expect(results.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, results.getByRole('button', { name: 'Delete results' }));
  await expect(deleteResults).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'Media cleanup' })).toContainText(
    `Detection results of ${fixtureVideo}: Storage cleanup complete.`,
  );
  await keyboardPress(page, page.getByRole('link', { name: 'Media' }));
  await keyboardPress(page, page.getByRole('button', { name: `Delete video ${fixtureVideo} of Training match` }));
  const deletion = page.getByRole('dialog', { name: 'Delete video' });
  await expect(deletion.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, deletion.getByRole('button', { name: 'Delete video' }));
  await expect(page.getByRole('row', { name: new RegExp(fixtureVideo) })).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'Media cleanup' })).toContainText(
    `${fixtureVideo}: Storage cleanup complete.`,
  );

  await keyboardPress(page, page.getByRole('link', { name: 'Email deliveries' }));
  const failedDelivery = page.getByRole('row').filter({
    has: page.getByRole('cell', { name: fixtureDelivery, exact: true }),
  });
  await expect(failedDelivery).toContainText('Delivery uncertain');
  await keyboardPress(page, page.getByRole('button', { name: `Retry email to ${fixtureDelivery}` }));
  await expect(page.getByRole('region', { name: 'Email retry receipts' })).toContainText(fixtureDelivery);

  await keyboardPress(page, page.getByRole('link', { name: 'Access denials' }));
  await expect(page.getByRole('table', { name: 'Access denials' })).toBeVisible();
  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  const notifications = page.getByLabel('Send me notification emails');
  await tabTo(page, notifications);
  await page.keyboard.press('Space');
  await keyboardPress(page, page.getByRole('button', { name: 'Save settings' }));
  await expect(page.getByRole('status')).toHaveText('You will no longer receive notification emails.');
  await keyboardPress(page, page.getByRole('button', { name: 'Sign out' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
});

test('a member activates and recovers an account using only the keyboard', async ({ page }) => {
  const password = 'first password for keyboard e2e';
  const reset = 'new password for keyboard e2e';
  const inviteToken = await waitForLink(keyboardMember.email, '/invitations', 20_000);
  await page.goto(`/invitations/${encodeURIComponent(inviteToken)}`);
  await expect(page.getByRole('heading', { name: 'Activate your account' })).toBeFocused();
  await expectAccessible(page);
  await keyboardFill(page, page.getByLabel('New password', { exact: true }), password);
  await keyboardFill(page, page.getByLabel('Repeat the new password'), password);
  await keyboardPress(page, page.getByRole('button', { name: 'Activate account' }));
  await expect(page.getByRole('status')).toHaveText('Your account is active.');
  await keyboardPress(page, page.getByRole('main').getByRole('link', { name: 'Sign in' }));

  await keyboardPress(page, page.getByRole('link', { name: 'Forgot your password?' }));
  await expect(page.getByRole('heading', { name: 'Reset your password' })).toBeFocused();
  await expectAccessible(page);
  await keyboardFill(page, page.getByLabel('Email address'), keyboardMember.email);
  await keyboardPress(page, page.getByRole('button', { name: 'Send reset link' }));
  await expect(page.getByRole('status')).toHaveText('Check your email.');
  const recoveryToken = await waitForLink(keyboardMember.email, '/recovery', 20_000);
  await page.goto(`/recovery/${encodeURIComponent(recoveryToken)}`);
  await expect(page.getByRole('heading', { name: 'Choose a new password' })).toBeFocused();
  await expectAccessible(page);
  await keyboardFill(page, page.getByLabel('New password', { exact: true }), reset);
  await keyboardFill(page, page.getByLabel('Repeat the new password'), reset);
  await keyboardPress(page, page.getByRole('button', { name: 'Change password' }));
  await expect(page.getByRole('status')).toHaveText('Your password is changed.');
  await keyboardPress(page, page.getByRole('main').getByRole('link', { name: 'Sign in' }));
  await keyboardFill(page, page.getByLabel('Email address'), keyboardMember.email);
  await keyboardFill(page, page.getByLabel('Password'), reset);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { name: 'No permission' })).toBeFocused();
});

test('a lost invitation response checks the submitted ID without replaying the invitation', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  let submissions = 0;
  let creationId: string | undefined;
  const reads: string[] = [];
  page.on('request', (request) => {
    const pathname = new URL(request.url()).pathname;
    if (request.method() === 'GET' && /\/api\/management\/v1\/members\/[^/]+$/.test(pathname)) {
      reads.push(pathname);
    }
  });
  await page.route('**/api/management/v1/members/invitations', async (route) => {
    submissions++;
    creationId = (route.request().postDataJSON() as { creationId?: string }).creationId;
    expect((await route.fetch()).status()).toBe(201);
    await route.abort('failed');
  });
  await page.getByLabel('Email address').fill('lost-invitation@e2e.example.org');
  await page.getByLabel('Name', { exact: true }).fill('Lost Invitation');
  await page.getByRole('button', { name: 'Send invitation' }).click();
  await expect(page.getByRole('status')).toHaveText('Invitation sent to lost-invitation@e2e.example.org.');
  expect(creationId).toMatch(/^[0-9a-f-]{36}$/);
  expect(reads).toEqual([`/api/management/v1/members/${creationId}`]);
  expect(submissions).toBe(1);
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
  ] as const) {
    await enterAdministrationPage(page, path, title);
    await expect(page).toHaveTitle(`${title} – Herberger club administration`);
    await expectAccessible(page);
    await page.setViewportSize({ width: 320, height: 900 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
    await page.setViewportSize({ width: 1280, height: 720 });
  }

  await page.goto('/members');
  const inviteButton = page.getByRole('button', { name: 'Send invitation' });
  const size = await inviteButton.boundingBox();
  expect(size?.width).toBeGreaterThanOrEqual(24);
  expect(size?.height).toBeGreaterThanOrEqual(24);
  await inviteButton.click();
  const failure = page.getByRole('alert');
  await expect(failure).toHaveAttribute('aria-live', 'assertive');
  await expect(failure).not.toBeEmpty();
  await page.getByRole('button', { name: 'Revoke access for Casey Coach' }).click();
  await expect(page.getByRole('dialog', { name: 'Revoke access' })).toBeVisible();
  await expectAccessible(page);
});

test('direct entry to Settings checks the session and has no WCAG 2.2 AA violations', async ({ page }) => {
  const signInResponse = await page.request.post('/api/management/v1/auth/sign-in', { data: administrator });
  expect(signInResponse.ok(), `Fixture sign-in: HTTP ${signInResponse.status()}`).toBe(true);

  await enterAdministrationPage(page, '/settings', 'Settings');
  await expect(page).toHaveTitle('Settings – Herberger club administration');
  await expectAccessible(page);
  await page.setViewportSize({ width: 320, height: 900 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
});

test('the session unavailable screen is accessible and its check is keyboard reachable', async ({ page }) => {
  const endpoint = '**/api/management/v1/me';
  expect((await page.request.post('/api/management/v1/auth/sign-in', { data: administrator })).ok()).toBe(true);
  await page.route(endpoint, (route) => route.fulfill({ status: 503 }));
  await page.goto('/settings');
  await expect(page.getByRole('heading', { name: 'Session unavailable' })).toBeFocused();
  const message = 'Your session could not be checked. Try again.';
  await expect(page.getByRole('alert').filter({ hasText: message })).toBeVisible();
  await expectAccessible(page);
  await page.unroute(endpoint);
  await keyboardPress(page, page.getByRole('button', { name: 'Check session again' }));
  await expect(page.getByRole('heading', { name: 'Settings' })).toBeFocused();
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
    await expect(page.getByRole('link', { name: 'Back to club administration' })).toBeVisible();
  }
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, page.getByRole('link', { name: 'Back to club administration' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeFocused();

  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, coach.email, coach.password);
  await expect(page.getByRole('heading', { level: 1, name: 'No permission' })).toBeVisible();
  await expect(page.getByText(/Ask Club administrator, one of the club’s administrators/)).toBeVisible();
  await expectAccessible(page);
});
