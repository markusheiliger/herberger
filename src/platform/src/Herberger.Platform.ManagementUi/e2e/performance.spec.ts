import { expect, test as base, type APIRequestContext, type Locator, type Page, type Request } from '@playwright/test';
import { backgroundTimeout, waitForBackgroundStatus } from './background-work';
import {
  administrator,
  coach,
  timingDelivery,
  timingJob,
  timingMember,
  timingRenderJob,
  timingVideo,
} from './environment';
import { interruptionBeforeCreation, lostRegistrationResponse } from './recovery-fixtures';
import { waitForLink } from './smtp-capture';
import { claimJob, finishJob, limitPageSize, uploadArtifact } from './staff-fixtures';

const managementApi = '/api/management/v1';
type Timing = { acknowledgement: number; completion: number };
type TimingOptions = {
  event?: 'click' | 'change';
  pending?: string | null;
  finalSelector?: string;
  act?: () => Promise<unknown>;
  read?: { path: string; status?: number };
};
type RecordTiming = (action: string, trigger: Locator, final: string, options?: TimingOptions) => Promise<void>;

const pendingButton = 'button[aria-busy="true"]';
const pendingList = '.list-status';
const actionResult = '.notices [role="status"]';
const dialog = 'dialog[open]';
const listTiming = { pending: pendingList, finalSelector: pendingList };
const inlineNavigation = { pending: null, finalSelector: 'main h1:focus' };
const dialogClosed = { pending: null, finalSelector: `body:not(:has(${dialog})) main h1` };
const coachingCandidates = /\/api\/management\/v1\/members\?.*\beligibleForCoaching=true\b/;

const test = base.extend<{ managementReadDiagnostics: undefined }>({
  managementReadDiagnostics: [
    async ({ page }, use, testInfo) => {
      const failures: string[] = [];
      const record = (request: Request, outcome: string) => {
        const path = new URL(request.url()).pathname;
        if (
          request.method() === 'GET' &&
          path.startsWith(`${managementApi}/`) &&
          !path.startsWith(`${managementApi}/auth/`)
        ) {
          failures.push(`GET ${path.replace(/[0-9a-f-]{36}/gi, ':id')}: ${outcome}`);
        }
      };
      page.on('requestfailed', (request) => record(request, request.failure()?.errorText ?? 'No response'));
      page.on('response', (response) => {
        if (!response.ok()) record(response.request(), `HTTP ${response.status()}`);
      });
      await use(undefined);
      if (testInfo.status !== testInfo.expectedStatus && failures.length > 0) {
        await testInfo.attach('Management read failures', { body: failures.join('\n'), contentType: 'text/plain' });
      }
    },
    { auto: true },
  ],
});

async function withListRead<T>(
  page: Page,
  { path, status = 200 }: NonNullable<TimingOptions['read']>,
  act: () => Promise<T>,
): Promise<T> {
  const [, result] = await Promise.all([
    page
      .waitForRequest(
        (request) => request.method() === 'GET' && new URL(request.url()).pathname === managementApi + path,
      )
      .then(async (request) => {
        const response = await request.response();
        const outcome =
          response === null ? (request.failure()?.errorText ?? 'no response') : `HTTP ${response.status()}`;
        expect(response?.status(), `GET ${path}: ${outcome}`).toBe(status);
      }),
    act(),
  ]);
  return result;
}

async function navigateToList(page: Page, name: string, path: string): Promise<void> {
  await test.step(`open ${name} and read its list`, () =>
    withListRead(page, { path }, () => page.getByRole('link', { name, exact: true }).click()));
}

async function readTiming(page: Page, attribute: string): Promise<Timing> {
  const body = page.locator('body');
  await expect(body).toHaveAttribute(attribute, /completion/);
  const value = await body.getAttribute(attribute);
  if (value === null) {
    throw new Error(`The browser did not record ${attribute}.`);
  }
  return JSON.parse(value) as Timing;
}

async function measure(
  page: Page,
  trigger: Locator,
  final: string,
  { event = 'click', pending = pendingButton, finalSelector = 'body', act = () => trigger.click() }: TimingOptions,
): Promise<Timing> {
  await expect(trigger).toBeVisible();
  await page.locator('body').evaluate((body) => delete body.dataset.timing);
  await trigger.evaluate(
    (element, { event, pending, final, finalSelector, pendingList, pendingButton }) => {
      const visibleText = (selector: string, text?: string) =>
        [...document.querySelectorAll(selector)].some((node) => {
          const rendered = node.textContent?.trim();
          return (
            node.getClientRects().length > 0 &&
            (text === undefined ? rendered : /^\d+ shown$/.test(text) ? rendered === text : rendered?.includes(text))
          );
        });
      element.addEventListener(
        event,
        () => {
          const start = performance.now();
          let acknowledgement: number | undefined;
          const sample = () => {
            const busy =
              pending === pendingButton
                ? element.isConnected && element.matches(pendingButton)
                : pending !== null && visibleText(pending, pending.endsWith(pendingList) ? 'Loading…' : undefined);
            if (busy) {
              acknowledgement ??= performance.now() - start;
            }
            if (!busy && visibleText(finalSelector, final) && (pending === null || acknowledgement !== undefined)) {
              observer.disconnect();
              document.removeEventListener('focusin', sample);
              const completion = performance.now() - start;
              document.body.dataset.timing = JSON.stringify({
                acknowledgement: acknowledgement ?? completion,
                completion,
              });
            }
          };
          const observer = new MutationObserver(sample);
          observer.observe(document.body, { subtree: true, attributes: true, childList: true, characterData: true });
          document.addEventListener('focusin', sample);
        },
        { capture: true, once: true },
      );
    },
    { event, pending, final, finalSelector, pendingList, pendingButton },
  );
  await act();
  return readTiming(page, 'data-timing');
}

test('management actions acknowledge within 100 ms and their p95 finishes within one second', async ({
  page,
  request,
}) => {
  const timings: Array<[string, Timing]> = [];
  const record: RecordTiming = async (action, trigger, final, options = {}) => {
    await test.step(action, async () => {
      const measureAction = () => measure(page, trigger, final, options);
      timings.push([action, await (options.read ? withListRead(page, options.read, measureAction) : measureAction())]);
    });
  };
  await accountActions(page, record);
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(administrator.email);
  await page.getByLabel('Password').fill(administrator.password);
  await record('sign in', page.getByRole('button', { name: 'Sign in' }), 'Invite a member');

  // Navigation has no click in the new document. Measure from navigation start and record DOM transitions there.
  await page.addInitScript(() => {
    if (location.pathname !== '/members') {
      return;
    }
    let acknowledgement: number | undefined;
    const observer = new MutationObserver(() => {
      if (document.querySelector('main > [aria-live]')?.textContent?.includes('Loading')) {
        acknowledgement ??= performance.now();
      }
      if (document.querySelector('main h1')?.textContent === 'Members') {
        observer.disconnect();
        document.body.dataset.entryTiming = JSON.stringify({
          acknowledgement: acknowledgement ?? -1,
          completion: performance.now(),
        });
      }
    });
    observer.observe(document, { subtree: true, attributes: true, childList: true, characterData: true });
  });
  await page.reload();
  timings.push(['session check', await readTiming(page, 'data-entry-timing')]);

  await page.route('**/api/management/v1/me', (route) => route.fulfill({ status: 503 }), { times: 1 });
  await page.goto('/settings');
  await record('recheck session', page.getByRole('button', { name: 'Check session again' }), 'Settings', {
    pending: 'main > [aria-live]',
    finalSelector: 'main h1',
  });
  await record('navigate to members and load first page', page.getByRole('link', { name: 'Members' }), ' shown', {
    ...listTiming,
    read: { path: '/members' },
  });
  await memberAndTeamActions(page, record);
  await staffActions(page, request, record);
  await mediaAndEmailActions(page, record);

  await record('open settings', page.getByRole('link', { name: 'Settings' }), 'Settings', inlineNavigation);
  const skipLink = page.getByRole('link', { name: 'Skip to main content' });
  await record('skip to main content', skipLink, 'Settings', {
    pending: null,
    finalSelector: 'main:focus h1',
    act: () => skipLink.press('Enter'),
  });
  const option = page.getByLabel('Send me notification emails');
  const wasEnabled = await option.isChecked();
  await option.setChecked(!wasEnabled);
  await record(
    'save settings',
    page.getByRole('button', { name: 'Save settings' }),
    wasEnabled ? 'You will no longer receive notification emails.' : 'You will receive notification emails.',
  );
  await record('sign out', page.getByRole('button', { name: 'Sign out' }), 'Sign in', { finalSelector: 'main h1' });

  await page.getByLabel('Email address').fill(coach.email);
  await page.getByLabel('Password').fill(coach.password);
  await record('sign in without administrator access', page.getByRole('button', { name: 'Sign in' }), 'No permission', {
    finalSelector: 'main h1',
  });
  await record('sign out from No permission', page.getByRole('button', { name: 'Sign out' }), 'Sign in', {
    finalSelector: 'main h1',
  });

  for (const [action, timing] of timings) {
    expect(timing.acknowledgement, `${action} showed no pending state`).toBeGreaterThanOrEqual(0);
    expect(timing.acknowledgement, `${action} acknowledgement (ms)`).toBeLessThanOrEqual(100);
  }
  const durations = timings.map(([, timing]) => timing.completion).sort((a, b) => a - b);
  expect(durations[Math.ceil(0.95 * durations.length) - 1], JSON.stringify(timings)).toBeLessThanOrEqual(1000);
});

async function accountActions(page: Page, record: RecordTiming): Promise<void> {
  const invitation = await waitForLink(timingMember.email, '/invitations', 20_000);
  await page.goto(`/invitations/${encodeURIComponent(invitation)}`);
  const fillPassword = async (password: string) => {
    await page.getByLabel('New password', { exact: true }).fill(password);
    await page.getByLabel('Repeat the new password').fill(password);
  };
  await fillPassword('original password for timing e2e');
  await record(
    'activate invitation',
    page.getByRole('button', { name: 'Activate account' }),
    'Your account is active.',
  );
  await record(
    'continue from account activation to sign in',
    page.getByRole('main').getByRole('link', { name: 'Sign in' }),
    'Sign in',
    inlineNavigation,
  );
  await record(
    'open password recovery',
    page.getByRole('link', { name: 'Forgot your password?' }),
    'Reset your password',
    inlineNavigation,
  );
  await record(
    'return from recovery to sign in',
    page.getByRole('link', { name: 'Back to sign in' }),
    'Sign in',
    inlineNavigation,
  );
  await page.getByRole('link', { name: 'Forgot your password?' }).click();
  await expect(page.getByRole('heading', { name: 'Reset your password' })).toBeVisible();
  await page.getByLabel('Email address').fill(timingMember.email);
  await record('request recovery', page.getByRole('button', { name: 'Send reset link' }), 'Check your email.');
  const recovery = await waitForLink(timingMember.email, '/recovery', 20_000);
  await page.goto(`/recovery/${encodeURIComponent(recovery)}`);
  await fillPassword('replacement password for timing e2e');
  await record('reset password', page.getByRole('button', { name: 'Change password' }), 'Your password is changed.');
  // The reset completion link returns to Sign in via the same route as activation.
}

async function memberAndTeamActions(page: Page, record: RecordTiming): Promise<void> {
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const confirm = (name: string) => page.getByRole('dialog').getByRole('button', { name, exact: true });
  const opening = { pending: null, finalSelector: `${dialog} h2` };
  await page.getByLabel('Email address').fill('timing@e2e.example.org');
  await page.getByLabel('Name', { exact: true }).fill('Timing Member');
  await record('invite', button('Send invitation'), 'Invitation sent to timing@e2e.example.org.');
  await record(
    'grant access',
    button('Grant administrator access for Timing Member'),
    'Timing Member now has administrator access.',
    { finalSelector: actionResult },
  );
  await record(
    'open demotion confirmation',
    button('Remove administrator access for Timing Member'),
    'Remove administrator access',
    opening,
  );
  // All destructive-action Cancel buttons share ConfirmDialog; the other editor closes share Dialog.
  await record('cancel confirmation', confirm('Cancel'), 'Members', dialogClosed);
  await button('Remove administrator access for Timing Member').click();
  await record(
    'remove access',
    confirm('Remove administrator access'),
    'Timing Member no longer has administrator access.',
  );
  await record('open revocation confirmation', button('Revoke access for Timing Member'), 'Revoke access', opening);
  await record('revoke access', confirm('Revoke access'), 'Timing Member’s access is revoked.');
  await record('reinvite', button('Invite again Timing Member'), 'A new invitation to Timing Member is on its way.', {
    finalSelector: actionResult,
  });
  const memberRecovery = await interruptionBeforeCreation(page, '/members/invitations', '/members');
  await page.getByLabel('Email address').fill('timing-recovery@e2e.example.org');
  await page.getByLabel('Name', { exact: true }).fill('Timing Recovery Member');
  await record('unconfirmed invitation', button('Send invitation'), 'The record could not be checked.');
  await record('check invitation submission', button('Check submission'), 'The record was not found.');
  await record(
    'retry invitation submission',
    button('Retry original submission'),
    'Invitation sent to timing-recovery@e2e.example.org.',
  );
  memberRecovery();
  // Chromium intercepts every request while any Playwright route is installed, even non-matching ones.
  // Leave real navigation reads outside the fault-injection and page-size override scopes.
  await page.unrouteAll({ behavior: 'wait' });

  await navigateToList(page, 'Teams', '/teams');
  await expect(page.getByRole('row').filter({ hasText: 'Training team' })).toBeVisible();
  await page.getByLabel('Team name').fill('Timing team');
  await record('create team', button('Create team'), 'Timing team is created.');
  await record('open rename editor', button('Rename Timing team'), 'Rename Timing team', opening);
  await record('cancel team editor', confirm('Cancel'), 'Teams', dialogClosed);
  await button('Rename Timing team').click();
  await page.getByLabel('New team name').fill('Renamed timing team');
  await record('rename team', confirm('Save name'), 'The team is now called Renamed timing team.');
  await limitPageSize(page, coachingCandidates, 1);
  const coachList = { pending: `${dialog} ${pendingList}`, finalSelector: `${dialog} ${pendingList}` };
  await record('open coach editor and load candidates', button('Edit coaches of Renamed timing team'), '1 shown', {
    ...coachList,
    read: { path: '/members' },
  });
  const candidate = page.getByRole('dialog').getByLabel(coach.displayName, { exact: true });
  await expect(candidate).toHaveCount(0);
  await record('page coach candidates', confirm('Load more'), '2 shown', { ...coachList, read: { path: '/members' } });
  await expect(candidate).toBeVisible();
  // Native fields echo edits immediately; the coach checkbox also updates a derived selection count.
  await record('select a coach', candidate, '1 selected.', { pending: null, finalSelector: `${dialog} fieldset p` });
  await record('assign coaches', confirm('Save coaches'), 'The coaches of Renamed timing team are saved.');
  await record('open archive confirmation', button('Archive team Renamed timing team'), 'Archive team', opening);
  await record('archive team', confirm('Archive team'), 'Renamed timing team is archived.');
  const teamRecovery = await interruptionBeforeCreation(page, '/teams', '/teams');
  await page.getByLabel('Team name').fill('Timing Recovery Team');
  await record('unconfirmed team creation', button('Create team'), 'The record could not be checked.');
  await record('check team submission', button('Check submission'), 'The record was not found.');
  await record('retry team submission', button('Retry original submission'), 'Timing Recovery Team is created.');
  teamRecovery();
  await page.unrouteAll({ behavior: 'wait' });

  const teams = /\/api\/management\/v1\/teams\?/;
  // Members, Teams, Media, Processing, Staff Managers, Email deliveries and Access denials
  // share AppShell navigation and usePagedList/DataTable for first and subsequent pages.
  await navigateToList(page, 'Members', '/members');
  await limitPageSize(page, teams, 1);
  await record('navigate to teams and load first page', page.getByRole('link', { name: 'Teams' }), '1 shown', {
    ...listTiming,
    read: { path: '/teams' },
  });
  await record('load next team page', button('Load more'), '2 shown', { ...listTiming, read: { path: '/teams' } });
  await page.goto('/unknown-management-page');
  await record(
    'return to administration from an unknown route',
    page.getByRole('link', { name: 'Back to club administration' }),
    ' shown',
    { ...listTiming, read: { path: '/members' } },
  );
  await page.route(teams, (route) => route.fulfill({ status: 503 }), { times: 1 });
  await withListRead(page, { path: '/teams', status: 503 }, () => page.goto('/teams'));
  await record('reload failed team list', button('Try again'), '1 shown', { ...listTiming, read: { path: '/teams' } });
  await page.route(/\/api\/management\/v1\/teams\?.*cursor=/, (route) => route.fulfill({ status: 503 }), { times: 1 });
  await record('failed next team page', button('Load more'), 'Retry next page', {
    pending: pendingList,
    finalSelector: '.table-wrap button',
    read: { path: '/teams', status: 503 },
  });
  await record('retry next team page', button('Retry next page'), '2 shown', {
    ...listTiming,
    read: { path: '/teams' },
  });
  await page.unrouteAll({ behavior: 'wait' });
}

async function staffActions(page: Page, request: APIRequestContext, record: RecordTiming): Promise<void> {
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  await navigateToList(page, 'Staff Managers', '/staff-managers');
  await page.getByLabel('Name', { exact: true }).fill('Timing Manager');
  await page.getByLabel('Contact email').fill('timing-manager@e2e.example.org');
  await record('register Staff Manager', button('Register Staff Manager'), 'Secret for Timing Manager', {
    finalSelector: `${dialog} h2`,
  });
  const secret = await page.getByLabel('Secret', { exact: true }).inputValue();
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await record('copy Staff Manager secret', button('Copy secret'), 'Copied.', { finalSelector: `${dialog} .hint` });
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(secret);
  await record('dismiss Staff Manager secret', button('I have stored the secret'), 'Staff Managers', dialogClosed);
  const credential = await claimJob(request, secret, timingJob);
  await claimJob(request, secret, timingRenderJob);
  const log = 'Timing detection worker started.';
  await uploadArtifact(request, credential, 'job-log', 'timing.log', 'text/plain', log);
  await limitPageSize(page, /\/staff-managers\/[^/]+\/attempts\?/, 1);
  await limitPageSize(page, /\/job-attempts\/[^/]+\/history\?/, 2);
  const attempts = {
    pending: `${dialog} ${pendingList}`,
    finalSelector: `${dialog} ${pendingList}`,
  };
  await record('read manager attempts', button('Show jobs of Timing Manager'), '1 shown', attempts);
  await record('load next manager attempt', button('Load more'), '2 shown', attempts);
  const detection = page.getByRole('row').filter({ hasText: 'Detection, attempt 1' });
  const logRegion = '[aria-label="Job log"]';
  const historyRegion = '[aria-label="Attempt history"]';
  const viewLog = button('View log');
  const viewHistory = detection.getByRole('button', { name: 'History' });
  await page.route(/\/job-attempts\/[^/]+\/log$/, (route) => route.fulfill({ status: 503 }), { times: 1 });
  await record('read attempt log unsuccessfully', viewLog, 'Try again', {
    pending: `${logRegion} [role="status"]`,
    finalSelector: `${logRegion} [role="alert"]`,
  });
  await record('retry attempt log', viewLog, log, {
    pending: `${logRegion} [role="status"]`,
    finalSelector: `${logRegion} pre`,
  });
  await page.route(/\/job-attempts\/[^/]+\/history\?/, (route) => route.fulfill({ status: 503 }), { times: 1 });
  await record('read attempt history unsuccessfully', viewHistory, 'Try again', {
    pending: `${historyRegion} [role="status"]`,
    finalSelector: `${historyRegion} [role="alert"]`,
  });
  await record('retry attempt history', viewHistory, 'Upload started', {
    pending: `${historyRegion} [role="status"]`,
    finalSelector: `${historyRegion} ol`,
  });
  await record('load next history event', button('Load more events'), 'Upload completed', {
    finalSelector: '[aria-label="Attempt history"] ol',
  });
  await button('Close').click();
  await page.unrouteAll({ behavior: 'wait' });
  const result = await uploadArtifact(
    request,
    credential,
    'detection-results',
    'results.json',
    'application/json',
    '{"players":[]}',
  );
  await finishJob(request, credential, result);
  await record('open manager revocation', button('Revoke Timing Manager'), 'Revoke Staff Manager', {
    pending: null,
    finalSelector: `${dialog} h2`,
  });
  const revoked = page.waitForResponse(/\/api\/management\/v1\/staff-managers\/[^/]+\/revoke$/);
  await record('revoke Staff Manager', button('Revoke Staff Manager'), 'Timing Manager is revoked.');
  const settlement = button('Check settlement for Timing Manager');
  const manager = page.getByRole('row').filter({ hasText: 'Timing Manager' });
  await waitForBackgroundStatus(
    page.request,
    (await revoked).url().replace(/\/revoke$/, ''),
    'settlementStatus',
    'completed',
  );
  await record('check manager settlement', settlement, 'Timing Manager: Settlement completed.', {
    finalSelector: '.notices [role="status"]',
  });
  await expect(manager).toContainText('Settlement completed');

  const registration = await lostRegistrationResponse(page);
  await page.getByLabel('Name', { exact: true }).fill('Timing Recovered Manager');
  await page.getByLabel('Contact email').fill('timing-recovered-manager@e2e.example.org');
  await record(
    'unconfirmed manager registration',
    button('Register Staff Manager'),
    'The registration could not be confirmed.',
  );
  await record(
    'check manager registration',
    button('Check registration'),
    'Timing Recovered Manager is registered, but its secret could not be recovered.',
  );
  registration();
  await page.unrouteAll({ behavior: 'wait' });

  const abandonedRegistration = await lostRegistrationResponse(page);
  const name = page.getByLabel('Name', { exact: true });
  await name.fill('Timing Restart Manager');
  await page.getByLabel('Contact email').fill('timing-restart-manager@e2e.example.org');
  await record(
    'unconfirmed registration before starting over',
    button('Register Staff Manager'),
    'Check registration',
    { finalSelector: 'form .row-actions button' },
  );
  await expect(button('Check registration')).toBeVisible();
  await record('start over after unconfirmed registration', button('Start over'), 'Register Staff Manager', {
    pending: null,
    finalSelector: 'form:has(input:focus) button[type="submit"]',
  });
  await expect(name).toBeFocused();
  await expect(button('Check registration')).toHaveCount(0);
  abandonedRegistration();
  await page.unrouteAll({ behavior: 'wait' });
}

async function mediaAndEmailActions(page: Page, record: RecordTiming): Promise<void> {
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const confirmation = { pending: null, finalSelector: `${dialog} h2` };
  const cleanup = page.getByRole('region', { name: 'Media cleanup' });
  await navigateToList(page, 'Processing', '/analyses');
  await expect(page.getByRole('row').filter({ hasText: timingVideo })).toContainText('Completed');
  const stage = page.getByLabel('Show');
  await record('filter processing', stage, timingVideo, {
    event: 'change',
    pending: pendingList,
    finalSelector: 'tbody',
    read: { path: '/analyses' },
    act: () => stage.selectOption('completed'),
  });
  await record(
    'open artifact removal',
    button(`Delete detection results of ${timingVideo}`),
    'Delete results',
    confirmation,
  );
  await record('remove artifact', button('Delete results'), 'Checking storage cleanup…', {
    finalSelector: '[aria-label="Media cleanup"]',
  });
  await expect(cleanup).toContainText(`Detection results of ${timingVideo}: Storage cleanup complete.`, {
    timeout: backgroundTimeout,
  });

  await navigateToList(page, 'Media', '/videos');
  await record(
    'open video removal',
    button(`Delete video ${timingVideo} of Training match`),
    'Delete video',
    confirmation,
  );
  await record('remove video', button('Delete video'), 'Checking storage cleanup…', {
    finalSelector: '[aria-label="Media cleanup"]',
  });
  await expect(cleanup).toContainText(`${timingVideo}: Storage cleanup complete.`, { timeout: backgroundTimeout });

  await navigateToList(page, 'Email deliveries', '/email-deliveries');
  const receipts = page.getByRole('region', { name: 'Email retry receipts' });
  const retryResponse = page.waitForResponse(/\/api\/management\/v1\/email-deliveries\/[^/]+\/retry\?/);
  await record('retry email', button(`Retry email to ${timingDelivery}`), `${timingDelivery}:`, {
    finalSelector: '[aria-label="Email retry receipts"] p',
  });
  const checkReceipt = button(`Check retry status for ${timingDelivery}`);
  const receiptPath = (await retryResponse).headers().location;
  expect(receiptPath).toMatch(/\/retries\/[0-9a-f-]+$/);
  await waitForBackgroundStatus(page.request, receiptPath, 'status', 'sent');
  await record('check email retry receipt', checkReceipt, `${timingDelivery}: Sent`, {
    finalSelector: '[aria-label="Email retry receipts"] p',
  });
  await expect(receipts.getByText(`${timingDelivery}: Sent`, { exact: true })).toBeVisible();
  const filter = page.getByLabel('Show');
  await record('filter delivery results', filter, coach.email, {
    event: 'change',
    pending: pendingList,
    finalSelector: 'tbody',
    read: { path: '/email-deliveries' },
    act: () => filter.selectOption('sent'),
  });
}
