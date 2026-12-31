import { expect, test, type APIRequestContext, type Locator, type Page } from '@playwright/test';
import { backgroundTimeout, waitForBackgroundStatus } from './background-work';
import { administrator, coach, timingDelivery, timingJob, timingMember, timingVideo } from './environment';
import { waitForLink } from './smtp-capture';
import { claimJob, finishJob, uploadArtifact } from './staff-fixtures';

type Timing = { acknowledgement: number; completion: number };
type TimingOptions = {
  event?: 'click' | 'change';
  pending?: string | null;
  finalSelector?: string;
  act?: () => Promise<unknown>;
};
type RecordTiming = (action: string, trigger: Locator, final: string, options?: TimingOptions) => Promise<void>;

const pendingButton = 'button[aria-busy="true"]';
const pendingList = '.list-status';
const dialog = 'dialog[open]';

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
    (element, { event, pending, final, finalSelector, pendingList }) => {
      const visibleText = (selector: string, text?: string) =>
        [...document.querySelectorAll(selector)].some(
          (node) =>
            node.getClientRects().length > 0 && (text ? node.textContent?.includes(text) : node.textContent?.trim()),
        );
      element.addEventListener(
        event,
        () => {
          const start = performance.now();
          let acknowledgement: number | undefined;
          const observer = new MutationObserver(() => {
            if (pending !== null && visibleText(pending, pending.endsWith(pendingList) ? 'Loading…' : undefined)) {
              acknowledgement ??= performance.now() - start;
            }
            if (visibleText(finalSelector, final) && (pending === null || acknowledgement !== undefined)) {
              observer.disconnect();
              const completion = performance.now() - start;
              document.body.dataset.timing = JSON.stringify({
                acknowledgement: acknowledgement ?? completion,
                completion,
              });
            }
          });
          observer.observe(document.body, { subtree: true, attributes: true, childList: true, characterData: true });
        },
        { capture: true, once: true },
      );
    },
    { event, pending, final, finalSelector, pendingList },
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
      timings.push([action, await measure(page, trigger, final, options)]);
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

  await memberAndTeamActions(page, record);
  await staffActions(page, request, record);
  await mediaAndEmailActions(page, record);

  await page.getByRole('link', { name: 'Settings' }).click();
  const option = page.getByLabel('Send me notification emails');
  const wasEnabled = await option.isChecked();
  await option.setChecked(!wasEnabled);
  await record(
    'save settings',
    page.getByRole('button', { name: 'Save settings' }),
    wasEnabled ? 'You will no longer receive notification emails.' : 'You will receive notification emails.',
  );
  await record('sign out', page.getByRole('button', { name: 'Sign out' }), 'Sign in', { finalSelector: 'main h1' });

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
  await page.goto('/recovery');
  await page.getByLabel('Email address').fill(timingMember.email);
  await record('request recovery', page.getByRole('button', { name: 'Send reset link' }), 'Check your email.');
  const recovery = await waitForLink(timingMember.email, '/recovery', 20_000);
  await page.goto(`/recovery/${encodeURIComponent(recovery)}`);
  await fillPassword('replacement password for timing e2e');
  await record('reset password', page.getByRole('button', { name: 'Change password' }), 'Your password is changed.');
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
  );
  await record(
    'open demotion confirmation',
    button('Remove administrator access for Timing Member'),
    'Remove administrator access',
    opening,
  );
  await record(
    'remove access',
    confirm('Remove administrator access'),
    'Timing Member no longer has administrator access.',
  );
  await record('open revocation confirmation', button('Revoke access for Timing Member'), 'Revoke access', opening);
  await record('revoke access', confirm('Revoke access'), 'Timing Member’s access is revoked.');
  await record('reinvite', button('Invite again Timing Member'), 'A new invitation to Timing Member is on its way.');

  await page.getByRole('link', { name: 'Teams' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Training team' })).toBeVisible();
  await page.getByLabel('Team name').fill('Timing team');
  await record('create team', button('Create team'), 'Timing team is created.');
  await record('open rename editor', button('Rename Timing team'), 'Rename Timing team', opening);
  await page.getByLabel('New team name').fill('Renamed timing team');
  await record('rename team', confirm('Save name'), 'The team is now called Renamed timing team.');
  await record(
    'open coach editor',
    button('Edit coaches of Renamed timing team'),
    'Coaches of Renamed timing team',
    opening,
  );
  await page.getByRole('dialog').getByLabel(coach.displayName).check();
  await record('assign coaches', confirm('Save coaches'), 'The coaches of Renamed timing team are saved.');
  await record('open archive confirmation', button('Archive team Renamed timing team'), 'Archive team', opening);
  await record('archive team', confirm('Archive team'), 'Renamed timing team is archived.');
  await page.route(/\/api\/management\/v1\/teams\?/, async (route) => {
    const url = new URL(route.request().url());
    url.searchParams.set('limit', '1');
    await route.continue({ url: url.href });
  });
  await page.goto('/teams');
  await record('paged teams read', button('Load more'), '2 shown', {
    pending: pendingList,
    finalSelector: pendingList,
  });
}

async function staffActions(page: Page, request: APIRequestContext, record: RecordTiming): Promise<void> {
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  await page.getByRole('link', { name: 'Staff Managers' }).click();
  await page.getByLabel('Name', { exact: true }).fill('Timing Manager');
  await page.getByLabel('Contact email').fill('timing-manager@e2e.example.org');
  await record('register Staff Manager', button('Register Staff Manager'), 'Secret for Timing Manager', {
    finalSelector: `${dialog} h2`,
  });
  const secret = await page.getByLabel('Secret', { exact: true }).inputValue();
  await button('I have stored the secret').click();
  const credential = await claimJob(request, secret, timingJob);
  const log = 'Timing detection worker started.';
  await uploadArtifact(request, credential, 'job-log', 'timing.log', 'text/plain', log);
  await record('read manager attempts', button('Show jobs of Timing Manager'), 'Detection, attempt 1', {
    pending: `${dialog} ${pendingList}`,
    finalSelector: `${dialog} tbody`,
  });
  await record('read attempt log', button('View log'), log, {
    pending: '[aria-label="Job log"] [role="status"]',
    finalSelector: '[aria-label="Job log"] pre',
  });
  await record('read attempt history', button('History'), 'Upload completed', {
    pending: '[aria-label="Attempt history"] [role="status"]',
    finalSelector: '[aria-label="Attempt history"] ol',
  });
  await button('Close').click();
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
}

async function mediaAndEmailActions(page: Page, record: RecordTiming): Promise<void> {
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const confirmation = { pending: null, finalSelector: `${dialog} h2` };
  const cleanup = page.getByRole('region', { name: 'Media cleanup' });
  await page.getByRole('link', { name: 'Processing' }).click();
  await expect(page.getByRole('row').filter({ hasText: timingVideo })).toContainText('Completed');
  const stage = page.getByLabel('Show');
  await record('filter processing', stage, timingVideo, {
    event: 'change',
    pending: pendingList,
    finalSelector: 'tbody',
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

  await page.getByRole('link', { name: 'Media' }).click();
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

  await page.getByRole('link', { name: 'Email deliveries' }).click();
  const receipts = page.getByRole('region', { name: 'Email retry receipts' });
  const retryResponse = page.waitForResponse(/\/api\/management\/v1\/email-deliveries\/[^/]+\/retry\?/);
  await record('retry email', button(`Retry email to ${timingDelivery}`), timingDelivery, {
    finalSelector: '[aria-label="Email retry receipts"]',
  });
  const checkReceipt = button(`Check retry status for ${timingDelivery}`);
  const retryUrl = new URL((await retryResponse).url());
  const operationId = retryUrl.searchParams.get('operationId');
  expect(operationId, 'The retry was issued with an operation ID').not.toBeNull();
  await waitForBackgroundStatus(
    page.request,
    `${retryUrl.pathname.replace(/\/retry$/, '/retries')}/${operationId}`,
    'status',
    'sent',
  );
  await checkReceipt.click();
  await expect(receipts.getByText(`${timingDelivery}: Sent`, { exact: true })).toBeVisible();
  const filter = page.getByLabel('Show');
  await record('filter delivery results', filter, coach.email, {
    event: 'change',
    pending: pendingList,
    finalSelector: 'tbody',
    act: () => filter.selectOption('sent'),
  });
}
