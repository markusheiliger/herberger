import { randomUUID } from 'node:crypto';
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page, type Route } from '@playwright/test';
import { backgroundTimeout, waitForBackgroundStatus } from './background-work';
import {
  administrator,
  auditDenialPath,
  coach,
  competingDelivery,
  deletionVideo,
  fixtureDelivery,
  fixtureJob,
  fixtureRenderJob,
  fixtureVideo,
  keyboardMember,
  resultsJob,
  resultsVideo,
  settlementRenderJob,
} from './environment';
import { interruptionBeforeCreation, lostRegistrationResponse } from './recovery-fixtures';
import { waitForLink } from './smtp-capture';
import { claimJob, finishJob, limitPageSize, uploadArtifact } from './staff-fixtures';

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
  await expect(field).toHaveValue(value);
}

async function keyboardPress(page: Page, button: Locator): Promise<void> {
  await tabTo(page, button);
  await page.keyboard.press('Enter');
}

async function keyboardSignInAsAdministrator(page: Page): Promise<void> {
  await page.goto('/sign-in');
  await keyboardFill(page, page.getByLabel('Email address'), administrator.email);
  await keyboardFill(page, page.getByLabel('Password'), administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeFocused();
}

async function signIn(page: Page, email: string, password: string): Promise<void> {
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL((url) => url.pathname !== '/sign-in');
}

async function seedManager(page: Page, displayName: string, contactEmail: string): Promise<string> {
  const token = (await page.context().cookies(page.url())).find((cookie) => cookie.name === 'XSRF-TOKEN');
  if (!token) throw new Error('The administrator session did not supply an antiforgery token.');
  const response = await page.request.post('/api/management/v1/staff-managers', {
    headers: { 'X-XSRF-TOKEN': decodeURIComponent(token.value) },
    data: { displayName, contactEmail, registrationId: randomUUID() },
  });
  expect(response.status()).toBe(201);
  const { secret } = (await response.json()) as { secret: string };
  return secret;
}

async function expectAccessible(page: Page): Promise<void> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  expect(results.violations, results.violations.map((v) => `${v.id}: ${v.help}`).join('\n')).toEqual([]);
}

async function expectAuditDenial(page: Page): Promise<void> {
  const audit = page.getByRole('table', { name: 'Access denials' });
  const entry = audit.getByRole('row').filter({
    has: page.getByRole('cell', { name: `GET ${auditDenialPath}`, exact: true }),
  });
  await expect(entry.getByRole('cell', { name: 'Anonymous', exact: true })).toBeVisible();
  await expect(entry.getByRole('cell', { name: 'Not signed in', exact: true })).toBeVisible();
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

async function failNextRequest(page: Page, endpoint: RegExp, detail: string): Promise<void> {
  await page.route(
    endpoint,
    (route) =>
      route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        json: { title: 'Temporarily unavailable', status: 503, detail },
      }),
    { times: 1 },
  );
}

async function expectDialogFailure(page: Page, dialog: Locator, detail: string): Promise<void> {
  const alert = dialog.getByRole('alert').filter({ hasText: detail });
  await expect(alert).toHaveText(detail);
  await expect(alert).toHaveAttribute('aria-live', 'assertive');
  await expect(page.locator('.notices [role="alert"]')).not.toContainText(detail);
}

async function holdNextAction(page: Page, endpoint: RegExp, method: string): Promise<() => void> {
  let release: () => void;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  let holding = false;
  // Unroute only after continuing: removing the last route earlier turns interception off and lets the request through.
  const hold = async (route: Route) => {
    if (holding || route.request().method() !== method) return route.fallback();
    holding = true;
    await held;
    await route.continue();
    await page.unroute(endpoint, hold);
  };
  await page.route(endpoint, hold);
  return () => release();
}

async function expectBlockedAction(page: Page, button: Locator): Promise<void> {
  await expect(button).toBeDisabled();
  await expect(button).toHaveAttribute('aria-busy', 'true');
  await expect(button).toHaveText('Please wait…');
  await keyboardPress(page, button);
  await expect(button).toBeFocused();
}

test('an administrator manages members and teams using only the keyboard', async ({ page }) => {
  const memberEmail = 'erin@e2e.example.org';
  const teamName = 'U15 Girls';

  await keyboardSignInAsAdministrator(page);

  // Members represents the standalone DataTable paging shared by the administration lists.
  const memberPages = /\/api\/management\/v1\/members\?limit=/;
  await limitPageSize(page, memberPages, 1);
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeFocused();
  const members = page.getByRole('table', { name: 'Members of the club' });
  const coachRow = members.getByRole('row').filter({ hasText: coach.email });
  await expect(page.getByText('1 shown', { exact: true })).toBeVisible();
  await expect(coachRow).toHaveCount(0);
  const moreMembers = page.getByRole('button', { name: 'Load more', exact: true });
  await keyboardPress(page, moreMembers);
  await expect(page.getByText('2 shown', { exact: true })).toBeVisible();
  await expect(coachRow).toContainText(coach.displayName);
  await expect(members.getByRole('row').filter({ hasText: administrator.email })).toBeVisible();
  await expect(moreMembers).toBeFocused();
  await expectAccessible(page);
  await page.unroute(memberPages);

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

  await limitPageSize(page, /\/api\/management\/v1\/members\?.*\beligibleForCoaching=true\b/, 1);
  const editCoaches = page.getByRole('button', { name: `Edit coaches of ${teamName}` });
  await keyboardPress(page, editCoaches);
  const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
  const candidate = coaches.getByRole('checkbox', { name: coach.displayName, exact: true });
  const moreCoaches = coaches.getByRole('button', { name: 'Load more', exact: true });
  await expect(coaches.getByText('1 shown', { exact: true })).toBeVisible();
  await expect(candidate).toHaveCount(0);
  await keyboardPress(page, moreCoaches);
  await expect(coaches.getByText('2 shown', { exact: true })).toBeVisible();
  await expect(moreCoaches).toBeFocused();
  await tabTo(page, candidate);
  await page.keyboard.press('Space');
  await expect(candidate).toBeChecked();
  await expectAccessible(page);
  const saveCoaches = coaches.getByRole('button', { name: 'Save coaches' });
  const coachError = 'The roster could not be saved. Try again.';
  await failNextRequest(page, /\/api\/management\/v1\/teams\/[^/]+\/coaches$/, coachError);
  await keyboardPress(page, saveCoaches);
  await expectDialogFailure(page, coaches, coachError);
  await expect(saveCoaches).toBeFocused();
  const rosterError = 'Select members who are eligible to coach this team.';
  await page.route(
    /\/api\/management\/v1\/teams\/[^/]+\/coaches$/,
    (route) =>
      route.fulfill({
        status: 400,
        contentType: 'application/problem+json',
        json: { title: 'Validation failed', status: 400, errors: { memberIds: [rosterError] } },
      }),
    { times: 1 },
  );
  await keyboardPress(page, saveCoaches);
  await expectDialogFailure(page, coaches, rosterError);
  await expect(coaches.getByRole('group')).toHaveAccessibleDescription(new RegExp(RegExp.escape(rosterError)));
  await expect(candidate).toBeChecked();
  await expect(saveCoaches).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, saveCoaches);
  await expect(page.getByRole('status')).toHaveText(`The coaches of ${teamName} are saved.`);
  await expect(page.getByRole('row', { name: new RegExp(teamName) })).toContainText('1 assigned');
  await keyboardPress(page, editCoaches);
  await keyboardPress(page, moreCoaches);
  await expect(candidate).toBeChecked();
  await page.keyboard.press('Escape');
  await expect(coaches).not.toBeVisible();

  await keyboardPress(page, page.getByRole('button', { name: `Rename ${teamName}` }));
  const rename = page.getByRole('dialog', { name: `Rename ${teamName}` });
  const newName = rename.getByLabel('New team name');
  const saveName = rename.getByRole('button', { name: 'Save name' });
  await tabTo(page, newName);
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.press('Backspace');
  await keyboardPress(page, saveName);
  const invalidName = 'The team name must be 1–120 characters long.';
  await expectDialogFailure(page, rename, invalidName);
  await expect(newName).toHaveAccessibleDescription(new RegExp(RegExp.escape(invalidName)));
  await expect(newName).toHaveAttribute('aria-invalid', 'true');
  await keyboardFill(page, newName, 'Training team');
  await keyboardPress(page, saveName);
  const conflict = 'An active team already has this name. Choose a different name.';
  await expectDialogFailure(page, rename, conflict);
  await expect(newName).toHaveAccessibleDescription(new RegExp(RegExp.escape(conflict)));
  await expectAccessible(page);
  await keyboardFill(page, newName, 'U16 Girls');
  const renameError = 'The team name could not be saved. Try again.';
  await failNextRequest(page, /\/api\/management\/v1\/teams\/[^/]+$/, renameError);
  await keyboardPress(page, saveName);
  await expectDialogFailure(page, rename, renameError);
  await expect(saveName).toBeFocused();
  await keyboardPress(page, saveName);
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
});

test('an administrator registers a Staff Manager and reads job diagnostics using only the keyboard', async ({
  page,
  request,
}) => {
  await signIn(page, administrator.email, administrator.password);
  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Staff Managers' })).toBeFocused();
  await expect(
    page.getByText('No Staff Manager is registered yet.', { exact: false }).or(page.getByText(/^\d+ shown$/)),
  ).toBeVisible();
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Training Manager');
  await keyboardFill(page, page.getByLabel('Contact email'), 'manager@e2e.example.org');
  await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
  const secretDialog = page.getByRole('dialog', { name: 'Secret for Training Manager' });
  await expect(secretDialog).toBeVisible();
  const secret = await secretDialog.getByLabel('Secret', { exact: true }).inputValue();
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  const copy = secretDialog.getByRole('button', { name: 'Copy secret' });
  await expect(copy).toBeFocused();
  await page.evaluate(() => {
    const writeText = navigator.clipboard.writeText;
    navigator.clipboard.writeText = () => {
      navigator.clipboard.writeText = writeText;
      return Promise.reject(new DOMException('Clipboard permission denied', 'NotAllowedError'));
    };
  });
  await keyboardPress(page, copy);
  await expectDialogFailure(page, secretDialog, "Copying didn't work. Select the secret and copy it.");
  await expect(copy).toBeFocused();
  const secretField = secretDialog.getByLabel('Secret', { exact: true });
  await tabTo(page, secretField);
  expect(await secretField.evaluate((field: HTMLInputElement) => [field.selectionStart, field.selectionEnd])).toEqual([
    0,
    secret.length,
  ]);
  await keyboardPress(page, copy);
  await expect(secretDialog.locator('[aria-live="polite"]')).toHaveText('Copied.');
  await expect(secretDialog.getByRole('alert')).toBeEmpty();
  await expect(copy).toBeFocused();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(secret);
  await expectAccessible(page);
  await keyboardPress(page, page.getByRole('button', { name: 'I have stored the secret' }));
  const jobCredential = await claimJob(request, secret, fixtureJob);
  await claimJob(request, secret, fixtureRenderJob);
  const log = 'Detection worker started.';
  await uploadArtifact(request, jobCredential, 'job-log', 'worker.log', 'text/plain', log);
  await limitPageSize(page, /\/staff-managers\/[^/]+\/attempts\?/, 1);
  await limitPageSize(page, /\/job-attempts\/[^/]+\/history\?/, 2);
  await keyboardPress(page, page.getByRole('button', { name: 'Show jobs of Training Manager' }));
  const attempts = page.getByRole('dialog', { name: 'Jobs of Training Manager' });
  await expect(attempts.getByText('1 shown', { exact: true })).toBeVisible();
  await page.route(/\/staff-managers\/[^/]+\/attempts\?.*cursor=/, (route) => route.fulfill({ status: 503 }), {
    times: 1,
  });
  await keyboardPress(page, attempts.getByRole('button', { name: 'Load more', exact: true }));
  const retryPage = attempts.getByRole('button', { name: 'Retry next page' });
  await expect(retryPage).toBeFocused();
  await keyboardPress(page, retryPage);
  await expect(attempts.getByText('2 shown', { exact: true })).toBeFocused();
  await expect(attempts.getByRole('row').filter({ hasText: 'Rendering, attempt 1' })).toBeVisible();
  const detection = attempts.getByRole('row').filter({ hasText: 'Detection, attempt 1' });
  const viewLog = detection.getByRole('button', { name: 'View log', exact: true });
  const viewHistory = detection.getByRole('button', { name: 'History', exact: true });
  const logError = 'The job log could not be read. Try again.';
  await failNextRequest(page, /\/api\/management\/v1\/job-attempts\/[^/]+\/log$/, logError);
  await keyboardPress(page, viewLog);
  await expectDialogFailure(page, attempts, logError);
  await expect(viewLog).toBeFocused();
  await keyboardPress(page, viewLog);
  const jobLog = attempts.getByRole('region', { name: 'Job log' });
  await expect(jobLog).toContainText(log);
  await expect(attempts.getByRole('alert')).toBeEmpty();
  await test.step('the displayed job log is current and cannot be activated again', async () => {
    const currentLog = detection.getByRole('button', { name: 'View log (shown)', exact: true });
    await expect(currentLog).toBeFocused();
    await expect(currentLog).toHaveAttribute('aria-current', 'true');
    await expect(currentLog).toBeDisabled();
    await page.keyboard.press('Enter');
    await expect(currentLog).toBeFocused();
    await expect(jobLog).toContainText(log);
  });
  const historyError = 'The attempt history could not be read. Try again.';
  await failNextRequest(page, /\/api\/management\/v1\/job-attempts\/[^/]+\/history\?/, historyError);
  await keyboardPress(page, viewHistory);
  await expectDialogFailure(page, attempts, historyError);
  await expect(viewHistory).toBeFocused();
  await expect(viewLog).toBeEnabled();
  await keyboardPress(page, viewHistory);
  const history = attempts.getByRole('region', { name: 'Attempt history' });
  await expect(history).toContainText('Upload started');
  await expect(attempts.getByRole('alert')).toBeEmpty();
  await test.step('the displayed history is current and leaves pagination keyboard reachable', async () => {
    const currentHistory = detection.getByRole('button', { name: 'History (shown)', exact: true });
    await expect(currentHistory).toBeFocused();
    await expect(currentHistory).toHaveAttribute('aria-current', 'true');
    await expect(currentHistory).toBeDisabled();
    await page.keyboard.press('Space');
    await expect(currentHistory).toBeFocused();
    await expect(history).toContainText('Upload started');
    await expect(history).not.toContainText('Upload completed');
  });
  const moreEvents = history.getByRole('button', { name: 'Load more events' });
  const pageError = 'More events could not be read. Try again.';
  await failNextRequest(page, /\/api\/management\/v1\/job-attempts\/[^/]+\/history\?.*cursor=/, pageError);
  await keyboardPress(page, moreEvents);
  await expectDialogFailure(page, attempts, pageError);
  await expect(moreEvents).toBeFocused();
  await keyboardPress(page, moreEvents);
  await expect(history).toContainText('Upload completed');
  await expect(attempts.getByRole('alert')).toBeEmpty();
  await expect(history.getByRole('heading', { name: 'Events', exact: true })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, attempts.getByRole('button', { name: 'Close' }));
});

test('an administrator revokes a Staff Manager and checks settlement using only the keyboard', async ({
  page,
  request,
}) => {
  await signIn(page, administrator.email, administrator.password);
  const name = 'Settlement Manager';
  const secret = await seedManager(page, name, 'settlement-manager@e2e.example.org');
  await claimJob(request, secret, settlementRenderJob);

  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  await keyboardPress(page, page.getByRole('button', { name: `Revoke ${name}` }));
  const manager = page.getByRole('dialog', { name: 'Revoke Staff Manager' });
  const revoked = page.waitForResponse(/\/api\/management\/v1\/staff-managers\/[^/]+\/revoke$/);
  await keyboardPress(page, manager.getByRole('button', { name: 'Revoke Staff Manager' }));
  await expect(page.getByRole('status')).toContainText(`${name} is revoked.`);
  await waitForBackgroundStatus(
    page.request,
    (await revoked).url().replace(/\/revoke$/, ''),
    'settlementStatus',
    'completed',
  );
  const settlement = page.getByRole('button', { name: `Check settlement for ${name}` });
  await keyboardPress(page, settlement);
  await expect(page.getByRole('status')).toHaveText(`${name}: Settlement completed.`);
  await expect(page.getByRole('row', { name: new RegExp(name) })).toContainText('Settlement completed');
  await expect(settlement).toBeFocused();
  await expectAccessible(page);
});

test('an administrator deletes detection results and sees completed cleanup using only the keyboard', async ({
  page,
  request,
}) => {
  await signIn(page, administrator.email, administrator.password);
  const secret = await seedManager(page, 'Results Manager', 'results-manager@e2e.example.org');
  const jobCredential = await claimJob(request, secret, resultsJob);
  const resultUpload = await uploadArtifact(
    request,
    jobCredential,
    'detection-results',
    'results.json',
    'application/json',
    '{"players":[]}',
  );
  await finishJob(request, jobCredential, resultUpload);

  await keyboardPress(page, page.getByRole('link', { name: 'Processing' }));
  const stage = page.getByLabel('Show');
  const analysis = page.getByRole('row').filter({ hasText: resultsVideo });
  await expect(analysis).toContainText('Completed');
  await tabTo(page, stage);
  await page.keyboard.press('End');
  await expect(stage).toHaveValue('withdrawn');
  await expect(analysis).toHaveCount(0);
  await page.keyboard.press('Home');
  await expect(stage).toHaveValue('');
  await expect(analysis).toContainText('Completed');
  const deleteResults = analysis.getByRole('button', { name: `Delete detection results of ${resultsVideo}` });
  await keyboardPress(page, deleteResults);
  const results = page.getByRole('dialog', { name: 'Delete results' });
  await expect(results.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, results.getByRole('button', { name: 'Delete results' }));
  await expect(deleteResults).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'Media cleanup' })).toContainText(
    `Detection results of ${resultsVideo}: Storage cleanup complete.`,
    { timeout: backgroundTimeout },
  );
});

test('an administrator deletes a video and sees completed cleanup using only the keyboard', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  await keyboardPress(page, page.getByRole('link', { name: 'Media' }));
  await keyboardPress(page, page.getByRole('button', { name: `Delete video ${deletionVideo} of Training match` }));
  const deletion = page.getByRole('dialog', { name: 'Delete video' });
  await expect(deletion.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, deletion.getByRole('button', { name: 'Delete video' }));
  await expect(page.getByRole('row', { name: new RegExp(deletionVideo) })).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'Media cleanup' })).toContainText(
    `${deletionVideo}: Storage cleanup complete.`,
    { timeout: backgroundTimeout },
  );
});

test('an administrator retries email and checks the sent receipt using only the keyboard', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  const failedDeliveries = /\/api\/management\/v1\/email-deliveries\?status=failed&limit=/;
  await limitPageSize(page, failedDeliveries, 1);
  await keyboardPress(page, page.getByRole('link', { name: 'Email deliveries' }));
  await keyboardPress(page, page.getByRole('button', { name: 'Load more', exact: true }));
  await expect(page.getByText('2 shown', { exact: true })).toBeVisible();
  const deliveryRow = page.getByRole('row').filter({
    has: page.getByRole('cell', { name: fixtureDelivery, exact: true }),
  });
  await expect(deliveryRow).toContainText('Delivery uncertain');
  const retryEndpoint = /\/api\/management\/v1\/email-deliveries\/[^/]+\/retry\?/;
  const releaseRetry = await holdNextAction(page, retryEndpoint, 'POST');
  const retryResponse = page.waitForResponse(retryEndpoint);
  const secondRetry = page.getByRole('button', {
    name: new RegExp(`Retry email to ${RegExp.escape(competingDelivery)}`),
  });
  try {
    await keyboardPress(page, page.getByRole('button', { name: `Retry email to ${fixtureDelivery}` }));
    await expect(page.getByRole('button', { name: /^Retrying…/ })).toBeVisible();
    await expectBlockedAction(page, secondRetry);
    await expect(page.getByRole('region', { name: 'Email retry receipts' })).toHaveCount(0);
  } finally {
    releaseRetry();
  }
  const receiptPath = (await retryResponse).headers().location;
  expect(receiptPath).toMatch(/\/retries\/[0-9a-f-]+$/);
  await expect(secondRetry).toBeEnabled();
  await expect(secondRetry).toBeFocused();
  await failNextRequest(page, retryEndpoint, 'The second delivery could not be retried. Try again.');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('alert').filter({ hasText: 'The second delivery could not be retried.' })).toBeVisible();
  await expect(secondRetry).toBeFocused();
  await page.unroute(failedDeliveries);
  await waitForBackgroundStatus(page.request, receiptPath, 'status', 'sent');
  await keyboardPress(page, page.getByRole('button', { name: `Check retry status for ${fixtureDelivery}` }));
  const receipt = page.getByRole('region', { name: 'Email retry receipts' });
  await expect(receipt.getByText(`${fixtureDelivery}: Sent`, { exact: true })).toBeFocused();
  const deliveryFilter = page.getByLabel('Show');
  await tabTo(page, deliveryFilter);
  await page.keyboard.press('End');
  await expect(deliveryFilter).toHaveValue('');
  await expect(deliveryRow).toContainText('Sent');
  await expectAccessible(page);
});

test('an administrator reads access denials, changes settings and signs out using only the keyboard', async ({
  page,
}) => {
  await keyboardSignInAsAdministrator(page);
  await keyboardPress(page, page.getByRole('link', { name: 'Access denials' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Access denials' })).toBeFocused();
  await expectAuditDenial(page);
  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  const notifications = page.getByLabel('Send me notification emails');
  const wasEnabled = await notifications.isChecked();
  await tabTo(page, notifications);
  await page.keyboard.press('Space');
  await keyboardPress(page, page.getByRole('button', { name: 'Save settings' }));
  await expect(page.getByRole('status')).toHaveText(
    wasEnabled ? 'You will no longer receive notification emails.' : 'You will receive notification emails.',
  );
  await keyboardPress(page, page.getByRole('button', { name: 'Sign out' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
});

test('member row actions remain keyboard reachable while another member is being saved', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  const button = (name: RegExp) => page.getByRole('button', { name });
  for (const [email, name] of [
    ['busy-first@e2e.example.org', 'Busy First'],
    ['busy-second@e2e.example.org', 'Busy Second'],
    ['busy-grant@e2e.example.org', 'Busy Grant'],
    ['busy-reinvite@e2e.example.org', 'Busy Reinvite'],
  ] as const) {
    await page.getByLabel('Email address').fill(email);
    await page.getByLabel('Name', { exact: true }).fill(name);
    await page.getByRole('button', { name: 'Send invitation' }).click();
    await expect(page.getByRole('status')).toHaveText(`Invitation sent to ${email}.`);
  }
  const revoke = button(/Revoke access for Busy Reinvite/);
  await expect(revoke).toBeEnabled();
  await keyboardPress(page, revoke);
  await keyboardPress(page, page.getByRole('dialog').getByRole('button', { name: 'Revoke access' }));
  await expect(page.getByRole('status')).toHaveText('Busy Reinvite’s access is revoked.');

  const grant = button(/Grant administrator access for Busy Grant/);
  const reinvite = button(/Invite again Busy Reinvite/);
  for (const [target, otherAccess, result] of [
    [grant, button(/Grant administrator access for Busy First/), 'Busy Grant now has administrator access.'],
    [
      reinvite,
      button(/Grant administrator access for Busy Second/),
      'A new invitation to Busy Reinvite is on its way.',
    ],
  ] as const) {
    await expect(otherAccess).toBeEnabled();
    const releaseSave = await holdNextAction(page, /\/api\/management\/v1\/members\/[^/]+$/, 'PATCH');
    try {
      await keyboardPress(page, otherAccess);
      await expect(otherAccess).toHaveText('Saving…');
      await expectBlockedAction(page, target);
    } finally {
      releaseSave();
    }
    await expect(target).toBeEnabled();
    await expect(target).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('status')).toHaveText(result);
  }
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
  await keyboardPress(page, page.getByRole('button', { name: 'Sign out' }));
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeFocused();
});

test('an administrator reconciles unconfirmed submissions using only the keyboard', async ({ page }) => {
  expect((await page.request.post('/api/management/v1/auth/sign-in', { data: administrator })).ok()).toBe(true);
  await enterAdministrationPage(page, '/members', 'Members');
  const button = (name: string) => page.getByRole('button', { name, exact: true });

  const memberRecovery = await interruptionBeforeCreation(page, '/members/invitations', '/members');
  const email = 'keyboard-recovery@e2e.example.org';
  await keyboardFill(page, page.getByLabel('Email address'), email);
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Keyboard Recovery Member');
  await keyboardPress(page, button('Send invitation'));
  await verifyCreationRecovery(page, `Invitation sent to ${email}.`);
  memberRecovery();

  await page.route(/\/api\/management\/v1\/teams\?/, (route) => route.fulfill({ status: 503 }), { times: 1 });
  await keyboardPress(page, page.getByRole('link', { name: 'Teams' }));
  await keyboardPress(page, button('Try again'));
  await expect(page.getByText(/^\d+ shown$/)).toBeFocused();
  const teamRecovery = await interruptionBeforeCreation(page, '/teams', '/teams');
  const team = 'Keyboard Recovery Team';
  await keyboardFill(page, page.getByLabel('Team name'), team);
  await keyboardPress(page, button('Create team'));
  await verifyCreationRecovery(page, `${team} is created.`);
  teamRecovery();

  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  const name = page.getByLabel('Name', { exact: true });
  await keyboardFill(page, name, 'Keyboard Recovered Manager');
  await keyboardFill(page, page.getByLabel('Contact email'), 'keyboard-recovered-manager@e2e.example.org');
  await page.route('**/api/management/v1/staff-managers', (route) => route.abort('failed'), { times: 1 });
  await keyboardPress(page, button('Register Staff Manager'));
  await keyboardPress(page, button('Start over'));
  await expect(name).toBeFocused();
  const registration = await lostRegistrationResponse(page);
  await keyboardPress(page, button('Register Staff Manager'));
  await expect(page.getByRole('alert')).toContainText('The registration could not be confirmed.');
  await expectAccessible(page);
  await keyboardPress(page, button('Check registration'));
  await expect(
    page.getByText(/Keyboard Recovered Manager is registered, but its secret could not be recovered/),
  ).toBeFocused();
  await expect(page.getByRole('row').filter({ hasText: 'Keyboard Recovered Manager' })).toHaveCount(1);
  await expect(page.getByLabel('Secret', { exact: true })).toHaveCount(0);
  registration();
  await expectAccessible(page);
});

async function verifyCreationRecovery(page: Page, success: string): Promise<void> {
  await expect(page.getByText('The record could not be checked. Check again before retrying.')).toBeFocused();
  await keyboardPress(page, page.getByRole('button', { name: 'Check submission' }));
  await expect(
    page.getByText('The record was not found. You can retry the original submission or check again.'),
  ).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, page.getByRole('button', { name: 'Retry original submission' }));
  await expect(page.getByRole('status')).toHaveText(success);
  await expect(page.getByText('The previous submission was confirmed.')).toBeFocused();
  await expectAccessible(page);
}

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
  const manager = 'Accessibility Scan Manager';
  await seedManager(page, manager, 'accessibility-scan-manager@e2e.example.org');
  for (const [path, title, cell] of [
    ['/members', 'Members', administrator.email],
    ['/teams', 'Teams', 'Training team'],
    ['/media', 'Media', fixtureVideo],
    ['/analyses', 'Processing status', fixtureVideo],
    ['/staff-managers', 'Staff Managers', manager],
    ['/email-deliveries', 'Email deliveries', competingDelivery],
    ['/access-denials', 'Access denials'],
  ] as const) {
    await enterAdministrationPage(page, path, title);
    await expect(page).toHaveTitle(`${title} – Herberger club administration`);
    if (cell === undefined) {
      await expectAuditDenial(page);
    } else {
      await expect(page.getByRole('cell', { name: cell, exact: true })).toBeVisible();
    }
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
