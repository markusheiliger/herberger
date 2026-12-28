import { randomUUID } from 'node:crypto';
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import type { ManagedAnalysis, ManagedVideo } from '../src/api/types';
import { administrator, baseURL, coach, failedAnalysisLinkVariable } from './environment';

const managementApi = '**/api/management/v1';
const unknownManagementPath = '/unknown-management-page';
const fixtureAdmin = { id: 'fixture-admin', displayName: 'Admin', isAdministrator: true };

async function stubAdministrator(page: Page): Promise<void> {
  await page.route(`${managementApi}/me`, (route) => route.fulfill({ json: fixtureAdmin }));
}

async function openManagementDocument(page: Page, path: string, title: string): Promise<void> {
  const response = await page.goto(path);
  // A readiness-gate response can load successfully in the browser without serving the app.
  expect(response?.status(), `Platform document status for ${path}`).toBe(200);
  expect(response?.headers()['content-type'], `Platform document content type for ${path}`).toMatch(/^text\/html\b/);
  await expect(page).toHaveURL(new URL(path, baseURL).href);
  await expect(
    page.getByRole('main').getByRole('heading', { level: 1, name: title, exact: true }),
    `Management UI heading after loading ${path}`,
  ).toBeVisible();
}

/** Presses Tab until the target has focus, proving it is reachable with the keyboard alone. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  await expect(target).toBeVisible();
  for (let presses = 0; presses < 60; presses++) {
    if (await target.evaluate((element) => element === document.activeElement)) {
      return;
    }
    await page.keyboard.press('Tab');
  }
  throw new Error('The element could not be reached with Tab.');
}

async function keyboardFill(page: Page, field: Locator, value: string): Promise<void> {
  await expect(field).toBeEditable();
  await tabTo(page, field);
  await page.keyboard.type(value);
  await expect(field).toHaveValue(value);
  await expect(field).toBeFocused();
}

async function keyboardPress(page: Page, button: Locator): Promise<void> {
  await expect(button).toBeEnabled();
  await tabTo(page, button);
  await page.keyboard.press('Enter');
}

/** A promise that a test can settle from outside, e.g. to hold a routed response. */
function deferred(): { promise: Promise<unknown>; resolve: () => void } {
  let resolve: () => void = () => undefined;
  const promise = new Promise<unknown>((settle) => {
    resolve = () => settle(undefined);
  });
  return { promise, resolve };
}

async function signIn(
  page: Page,
  email: string,
  password: string,
  expected: { sessionStatus: 200 | 403; heading: string },
): Promise<void> {
  await page.goto('/sign-in');
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  const [submission, session] = await Promise.all([
    page.waitForResponse(`${managementApi}/auth/sign-in`),
    page.waitForResponse(`${managementApi}/me`),
    submitSignIn(page, email, password),
  ]);
  expect(submission.status(), 'Sign-in response').toBe(200);
  expect(session.status(), 'Session check after sign-in').toBe(expected.sessionStatus);
  await expect(page.getByRole('heading', { level: 1, name: expected.heading })).toBeFocused();
}

async function submitSignIn(page: Page, email: string, password: string): Promise<void> {
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

async function expectAccessible(page: Page): Promise<void> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  expect(results.violations, results.violations.map((v) => `${v.id}: ${v.help}`).join('\n')).toEqual([]);
}

const receiptCreatedAt = '2026-01-01T10:00:00Z';
const receiptVideo = {
  id: 'receipt-video',
  matchId: 'receipt-match',
  originalFileName: 'Receipt.mkv',
  matchTitle: 'Home game',
  teamName: 'Juniors',
  inspectionState: 'accepted',
  sizeBytes: 100,
  createdAt: receiptCreatedAt,
  version: 1,
};

async function stubMediaList(page: Page, video: ManagedVideo, isRemoved: () => boolean): Promise<void> {
  const now = new Date('2026-01-01T00:00:00Z');
  await page.clock.install({ time: now });
  // Fixture setup must not spend the app's read deadlines waiting for Playwright to service its routes.
  await page.clock.pauseAt(new Date(now.getTime() + 1000));
  await page.route(`${managementApi}/videos?*`, (route) =>
    route.fulfill({ json: { items: isRemoved() ? [] : [video], nextCursor: null } }),
  );
}

async function mediaDeleteButton(page: Page, video: ManagedVideo): Promise<Locator> {
  await expect(page.getByRole('heading', { level: 1, name: 'Media' })).toBeVisible();
  const row = page
    .getByRole('table', { name: 'Videos of the club' })
    .getByRole('row')
    .filter({ has: page.getByRole('cell', { name: video.originalFileName, exact: true }) });
  await expect(row).toBeVisible();
  const button = row.getByRole('button', {
    name: `Delete video ${video.originalFileName} of ${video.matchTitle}`,
    exact: true,
  });
  await expect(button).toBeEnabled();
  await page.clock.resume();
  return button;
}

const receiptArtifact = {
  id: 'receipt-artifact',
  kind: 'overlay-video',
  sizeBytes: 100,
  createdAt: receiptCreatedAt,
  version: 1,
};
const receiptAnalysis = {
  id: 'receipt-analysis',
  videoId: receiptVideo.id,
  videoFileName: receiptVideo.originalFileName,
  matchTitle: receiptVideo.matchTitle,
  teamName: receiptVideo.teamName,
  requestedByName: 'Club coach',
  stage: 'completed',
  stageChangedAt: receiptCreatedAt,
  artifacts: [receiptArtifact],
};
const receiptDelivery = {
  id: 'receipt-email',
  recipient: 'receipt@example.org',
  template: 'invitation',
  status: 'failed',
  attemptCount: 3,
  createdAt: receiptCreatedAt,
};

test.describe('feedback inside an unrelated modal', () => {
  const manager = {
    id: 'history-runner',
    displayName: 'History runner',
    contactEmail: 'history@example.org',
    status: 'active',
    registeredAt: receiptCreatedAt,
  };
  const management = '**/api/management/v1';
  const managers = `${management}/staff-managers`;

  test.beforeEach(async ({ page }) => {
    await page.route(`${management}/me`, (route) =>
      route.fulfill({ json: { id: 'modal-admin', displayName: 'Admin', isAdministrator: true } }),
    );
    await page.route(`${managers}?*`, (route) => route.fulfill({ json: { items: [manager], nextCursor: null } }));
    await page.route(`${managers}/${manager.id}/attempts?*`, (route) =>
      route.fulfill({ json: { items: [], nextCursor: null } }),
    );
    const now = new Date('2026-01-01T00:00:00Z');
    await page.clock.install({ time: now });
    await page.clock.pauseAt(new Date(now.getTime() + 1000));
  });

  async function openHistory(page: Page) {
    const opener = page.getByRole('button', { name: `Show jobs of ${manager.displayName}` });
    await keyboardPress(page, opener);
    const dialog = page.getByRole('dialog', { name: `Jobs of ${manager.displayName}` });
    const close = dialog.getByRole('button', { name: 'Close' });
    await expect(close).toBeFocused();
    return { dialog, close, opener };
  }

  async function expectFeedback(dialog: Locator, priority: 'polite' | 'assertive', text: string) {
    const message = dialog.locator(`[aria-live="${priority}"]`).getByText(text, { exact: true });
    await expect(message).toBeVisible();
    return message;
  }

  for (const scenario of [
    {
      page: '/members',
      list: '/members',
      caption: 'Members of the club',
      item: {
        id: 'paging-member',
        displayName: 'Paging member',
        email: 'paging@example.org',
        status: 'active',
        isAdministrator: false,
        invitedAt: receiptCreatedAt,
        version: 1,
      },
      opener: 'Revoke access for Paging member',
      dialog: 'Revoke access',
    },
    {
      page: '/teams',
      list: '/teams',
      caption: 'Teams of the club',
      item: { id: 'paging-team', name: 'Paging team', archived: false, version: 1 },
      opener: 'Archive team Paging team',
      dialog: 'Archive team',
    },
    {
      page: '/media',
      list: '/videos',
      caption: 'Videos of the club',
      item: receiptVideo,
      opener: `Delete video ${receiptVideo.originalFileName} of ${receiptVideo.matchTitle}`,
      dialog: 'Delete video',
    },
    {
      page: '/analyses',
      list: '/analyses',
      caption: 'Processing requests of the club',
      item: receiptAnalysis,
      next: { videoFileName: 'Next.mkv' },
      opener: `Delete overlay video of ${receiptVideo.originalFileName}`,
      dialog: 'Delete artifact',
    },
    {
      page: '/staff-managers',
      list: '/staff-managers',
      caption: 'Staff Manager registrations',
      item: manager,
      opener: `Show jobs of ${manager.displayName}`,
      dialog: `Jobs of ${manager.displayName}`,
    },
  ]) {
    test(`${scenario.caption} announces pagination in an unrelated modal`, async ({ page }) => {
      const nextRow = 'Second page row';
      const { promise: requested, resolve: markRequested } = deferred();
      const { promise: released, resolve: release } = deferred();
      await page.route(`${management}${scenario.list}?*`, async (route) => {
        if (new URL(route.request().url()).searchParams.has('cursor')) {
          markRequested();
          await released;
          await route.fulfill({
            json: {
              items: [
                {
                  ...scenario.item,
                  id: 'next-row',
                  name: nextRow,
                  displayName: nextRow,
                  matchTitle: nextRow,
                  ...('next' in scenario ? scenario.next : {}),
                },
              ],
              nextCursor: null,
            },
          });
        } else {
          await route.fulfill({ json: { items: [scenario.item], nextCursor: 'next' } });
        }
      });
      await page.goto(scenario.page);
      const list = page.getByRole('region', { name: scenario.caption });
      const opener = list.getByRole('button', { name: scenario.opener, exact: true });
      const dialog = page.getByRole('dialog', { name: scenario.dialog });
      const dismiss = dialog.getByRole('button', { name: /^(Cancel|Close)$/ });
      const progress = `${scenario.caption}: Loading…`;
      const result = '1 more item loaded. 2 shown. No more items.';
      try {
        await keyboardPress(page, list.getByRole('button', { name: 'Load more' }));
        await requested;
        await keyboardPress(page, opener);
        await expect(dismiss).toBeFocused();
        await expectFeedback(dialog, 'polite', progress);
        await expect(dialog.getByText(progress, { exact: true })).toHaveCount(1);
      } finally {
        release();
      }
      await expectFeedback(dialog, 'polite', `${scenario.caption}: ${result}`);
      await expect(dialog.getByText(`${scenario.caption}: ${result}`, { exact: true })).toHaveCount(1);
      await expect(dialog.getByText(progress, { exact: true })).toHaveCount(0);
      await expect(dialog.getByRole('button', { name: /load more/i })).toHaveCount(0);
      await expect(dialog.getByText(nextRow, { exact: true })).toHaveCount(0);
      await expect(dismiss).toBeFocused();
      await page.keyboard.press('Escape');
      await expect(opener).toBeFocused();
      await expect(list.getByText(result, { exact: true })).toBeVisible();
      await expect(list.getByRole('cell', { name: nextRow, exact: true })).toBeVisible();
      await keyboardPress(page, opener);
      await expect(dismiss).toBeFocused();
      await expect(dialog.getByText(`${scenario.caption}: ${result}`, { exact: true })).toHaveCount(0);
      await page.keyboard.press('Escape');
      await expect(list.getByText(result, { exact: true })).toBeVisible();
    });
  }

  test('a load-more error stays on the list when the jobs dialog reopens', async ({ page }) => {
    const { promise: requested, resolve: markRequested } = deferred();
    const { promise: released, resolve: release } = deferred();
    const caption = 'Staff Manager registrations';
    const error = 'The next page could not be loaded. Try again.';
    await page.route(`${managers}?*`, async (route) => {
      if (new URL(route.request().url()).searchParams.has('cursor')) {
        markRequested();
        await released;
        return route.fulfill({ status: 503, json: { title: error } });
      }
      return route.fulfill({ json: { items: [manager], nextCursor: 'next' } });
    });
    await page.goto('/staff-managers');
    const list = page.getByRole('region', { name: caption });
    const dialog = page.getByRole('dialog', { name: `Jobs of ${manager.displayName}` });
    const close = dialog.getByRole('button', { name: 'Close' });
    try {
      await keyboardPress(page, list.getByRole('button', { name: 'Load more' }));
      await requested;
      await openHistory(page);
    } finally {
      release();
    }
    const result = `${caption}: ${error}`;
    await expectFeedback(dialog, 'assertive', result);
    await expect(dialog.getByText(result, { exact: true })).toHaveCount(1);
    await expect(close).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(list.getByRole('alert')).toHaveText(error);
    await openHistory(page);
    await expect(dialog.getByText(result, { exact: true })).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(list.getByRole('alert')).toHaveText(error);
  });

  for (const outcome of ['loaded', 'failed'] as const) {
    test(`a first-page retry that ${outcome} is not replayed in a reopened dialog`, async ({ page }) => {
      const { promise: requested, resolve: markRequested } = deferred();
      const { promise: released, resolve: release } = deferred();
      const caption = 'Staff Manager registrations';
      const error = 'The registration list could not be loaded. Try again.';
      let requests = 0;
      await page.route(`${managers}?*`, async (route) => {
        if (++requests > 1) {
          markRequested();
          await released;
          if (outcome === 'loaded') {
            return route.fulfill({ json: { items: [manager], nextCursor: null } });
          }
        }
        return route.fulfill({ status: 503, json: { status: 503, title: error } });
      });
      await page.route(managers, (route) =>
        route.fulfill({ status: 201, json: { ...manager, secret: 'a'.repeat(64) } }),
      );
      await page.goto('/staff-managers');
      const list = page.getByRole('region', { name: caption });
      const dialog = page.getByRole('dialog', { name: `Secret for ${manager.displayName}` });
      const copy = dialog.getByRole('button', { name: 'Copy secret' });
      const openSecret = async () => {
        await page.getByLabel('Name', { exact: true }).fill(manager.displayName);
        await page.getByLabel('Contact email').fill(manager.contactEmail);
        await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
        await expect(copy).toBeFocused();
      };

      try {
        await expect(list.getByText(error, { exact: true })).toBeVisible();
        await keyboardPress(page, list.getByRole('button', { name: 'Try again' }));
        await requested;
        await openSecret();
        await expectFeedback(dialog, 'polite', `${caption}: Loading…`);
      } finally {
        release();
      }
      const result = outcome === 'loaded' ? 'List loaded.' : error;
      const modalResult = `${caption}: ${result}`;
      await expectFeedback(dialog, outcome === 'loaded' ? 'polite' : 'assertive', modalResult);
      await expect(dialog.getByText(modalResult, { exact: true })).toHaveCount(1);
      await expect(copy).toBeFocused();
      await page.keyboard.press('Escape');
      await expect(list.getByText(result, { exact: true })).toBeVisible();
      await openSecret();
      await expect(dialog.getByText(modalResult, { exact: true })).toHaveCount(0);
      await page.keyboard.press('Escape');
      await expect(list.getByText(result, { exact: true })).toBeVisible();
    });
  }

  test('job history announces its own pagination only once', async ({ page }) => {
    const attempt = {
      id: 'history-attempt',
      jobKind: 'detection',
      attemptNumber: 1,
      claimedAt: receiptCreatedAt,
    };
    const { promise: released, resolve: release } = deferred();
    await page.route(`${managers}/${manager.id}/attempts?*`, async (route) => {
      const more = new URL(route.request().url()).searchParams.has('cursor');
      if (more) await released;
      await route.fulfill({
        json: {
          items: [more ? { ...attempt, id: 'next-attempt', attemptNumber: 2 } : attempt],
          nextCursor: more ? null : 'next',
        },
      });
    });
    await page.goto('/staff-managers');
    const { dialog } = await openHistory(page);
    const status = dialog.locator('[aria-live="polite"]');
    try {
      await keyboardPress(page, dialog.getByRole('button', { name: 'Load more' }));
      await expect(status.getByText(/Loading…/)).toHaveCount(1);
    } finally {
      release();
    }
    await expect(status.getByText(/1 more item loaded\. 2 shown\. No more items\./)).toHaveCount(1);
    await expect(dialog.getByRole('row', { name: /Detection, attempt 2/i })).toBeFocused();
  });

  for (const scenario of [
    {
      name: 'video deletion',
      page: '/media',
      list: '/videos',
      item: receiptVideo,
      mutation: `/videos/${receiptVideo.id}`,
      opener: 'Delete video Receipt.mkv of Home game',
      confirm: 'Delete video',
      label: 'Receipt.mkv',
    },
    {
      name: 'artifact deletion',
      page: '/analyses',
      list: '/analyses',
      item: receiptAnalysis,
      mutation: `/artifacts/${receiptArtifact.id}`,
      opener: 'Delete overlay video of Receipt.mkv',
      confirm: 'Delete artifact',
      label: 'Overlay video of Receipt.mkv',
    },
    {
      name: 'email retry',
      page: '/email-deliveries',
      list: '/email-deliveries',
      item: receiptDelivery,
      mutation: `/email-deliveries/${receiptDelivery.id}/retry`,
      opener: 'Retry email to receipt@example.org',
      confirm: null,
      label: 'Email to receipt@example.org',
    },
  ]) {
    for (const terminalFailure of [false, true]) {
      test(`${scenario.name} keeps progress and ${terminalFailure ? 'terminal failure' : 'completion'} available without taking focus`, async ({
        page,
      }) => {
        const email = scenario.confirm === null;
        let polls = 0;
        let submissions = 0;
        let status: 'unavailable' | 'running' | 'finished' = 'unavailable';
        const initial = { status: 'pending', totalObjects: 3, remainingObjects: 3 };
        await page.route(`${management}${scenario.list}?*`, (route) =>
          route.fulfill({ json: { items: [scenario.item], nextCursor: null } }),
        );
        await page.route(`${management}${scenario.mutation}?*`, async (route) => {
          submissions++;
          const id = new URL(route.request().url()).searchParams.get('operationId');
          const receipt = email ? `${scenario.mutation.slice(0, -6)}/retries/${id}` : `/media-deletions/${id}`;
          await page.route(`${management}${receipt}`, (poll) => {
            polls++;
            if (status === 'unavailable') return poll.fulfill({ status: 503 });
            if (!email && status === 'finished' && terminalFailure) return poll.fulfill({ status: 404 });
            return poll.fulfill({
              json: email
                ? { status: status === 'finished' ? (terminalFailure ? 'failed' : 'sent') : 'queued' }
                : status === 'finished'
                  ? { ...initial, status: 'completed', remainingObjects: 0 }
                  : { ...initial, remainingObjects: 1 },
            });
          });
          return route.fulfill({ status: 202, json: email ? {} : initial });
        });
        await page.goto(scenario.page);
        await keyboardPress(page, page.getByRole('button', { name: scenario.opener, exact: true }));
        if (scenario.confirm !== null) {
          await keyboardPress(
            page,
            page.getByRole('dialog').getByRole('button', { name: scenario.confirm, exact: true }),
          );
        }
        const progress = `${scenario.label}: ${email ? 'Queued for delivery.' : '0 of 3 stored files removed.'}`;
        const background = page.getByRole('region', { name: 'Background operations' });
        await expect(background.getByText(progress, { exact: true })).toBeVisible();
        await expect(page.getByRole('dialog')).toHaveCount(0);
        await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
        const { dialog, close, opener } = await openHistory(page);
        await expectFeedback(dialog, 'polite', progress);
        const failureText = `${scenario.label}: ${email ? 'Delivery' : 'Cleanup'} status is unavailable. It will be checked again automatically.`;

        await page.clock.runFor(1000);
        const failure = await expectFeedback(dialog, 'assertive', failureText);
        const firstAlert = await failure.elementHandle();
        const observer = await failure.evaluateHandle((element) => {
          const region = element.parentElement;
          if (region === null) throw new Error('Expected the failure message inside a live region.');
          const changes: MutationRecord[] = [];
          const observer = new MutationObserver((records) => changes.push(...records));
          observer.observe(region, { childList: true, characterData: true, subtree: true });
          return changes;
        });
        await page.clock.runFor(1000);
        await expect.poll(() => polls).toBe(2);
        expect(await firstAlert?.evaluate((element) => element.isConnected)).toBe(true);
        expect(await observer.evaluate((changes) => changes.length)).toBe(0);
        await expect(close).toBeFocused();

        status = 'running';
        await page.clock.runFor(1000);
        await expectFeedback(dialog, 'polite', email ? progress : `${scenario.label}: 2 of 3 stored files removed.`);
        status = 'finished';
        await page.clock.runFor(1000);
        const result = `${scenario.label}: ${
          terminalFailure
            ? email
              ? 'Delivery failed again. Check the last error before retrying.'
              : 'Cleanup status could not be found. Ask the Platform operator to check media cleanup.'
            : email
              ? 'Sent.'
              : 'Storage cleanup complete.'
        }`;
        await expectFeedback(dialog, terminalFailure ? 'assertive' : 'polite', result);
        await expect(dialog.getByText(result, { exact: true })).toHaveCount(1);
        await expect(close).toBeFocused();
        await expect(dialog.getByRole('button', { name: /Dismiss/ })).toHaveCount(0);
        await page.keyboard.press('Escape');
        await expect(opener).toBeFocused();
        await expect(background.getByText(result, { exact: true })).toBeVisible();
        await openHistory(page);
        await expect(dialog.getByText(result, { exact: true })).toHaveCount(0);
        await page.keyboard.press('Escape');
        await expect(background.getByText(result, { exact: true })).toBeVisible();
        expect(submissions).toBe(1);
      });
    }
  }

  test('revocation settlement reports failures and completion in a different job history', async ({ page }) => {
    const revoked = { ...manager, id: 'revoked-runner', displayName: 'Revoked runner', status: 'revoked' };
    let status = 'pending';
    await page.route(`${managers}?*`, (route) =>
      route.fulfill({ json: { items: [manager, { ...revoked, settlementStatus: 'pending' }], nextCursor: null } }),
    );
    await page.route(`${managers}/${revoked.id}`, (route) =>
      route.fulfill({ json: { ...revoked, settlementStatus: status } }),
    );
    await page.goto('/staff-managers');
    const { dialog, close, opener } = await openHistory(page);
    await expectFeedback(dialog, 'polite', 'Revoked runner: Closing open attempts.');
    status = 'retrying';
    await page.clock.runFor(1000);
    await expectFeedback(
      dialog,
      'assertive',
      'Revoked runner: Closing attempts failed. The Platform will retry automatically.',
    );
    await expect(close).toBeFocused();
    status = 'completed';
    await page.clock.runFor(1000);
    await expectFeedback(dialog, 'polite', 'Revoked runner: All open attempts closed.');
    await expect(close).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(opener).toBeFocused();
    await expect(page.getByRole('cell', { name: 'All open attempts closed.' })).toBeVisible();
    await openHistory(page);
    await expect(dialog.getByText('Revoked runner: All open attempts closed.', { exact: true })).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(page.getByRole('cell', { name: 'All open attempts closed.' })).toBeVisible();
  });
});

for (const scenario of [
  {
    page: '/analyses',
    parameter: 'stage',
    matching: 'waiting',
    empty: 'detecting',
    item: { ...receiptAnalysis, stage: 'waiting' },
    cell: receiptAnalysis.videoFileName,
    emptyGuidance: 'Nothing is in this stage. Choose Everything under Show to view all stages.',
    live: true,
  },
  {
    page: '/email-deliveries',
    parameter: 'status',
    matching: 'queued',
    empty: 'sent',
    item: { ...receiptDelivery, status: 'queued' },
    cell: receiptDelivery.recipient,
    emptyGuidance: 'No sent email deliveries. Choose All deliveries under Show to view other statuses.',
    live: false,
  },
]) {
  test(`keyboard filter on ${scenario.page} displays and announces matching and empty results without moving focus`, async ({
    page,
  }) => {
    const management = '**/api/management/v1';
    await page.route(`${management}/me`, (route) =>
      route.fulfill({ json: { id: 'filter-admin', displayName: 'Admin', isAdministrator: true } }),
    );
    const matchingResponse = deferred();
    const supersededResponse = deferred();
    const supersededSettled = deferred();
    let refreshed = false;
    let supersede = false;
    await page.route(`${management}${scenario.page}?*`, async (route) => {
      const value = new URL(route.request().url()).searchParams.get(scenario.parameter);
      if (value === scenario.matching) {
        if (supersede) {
          await supersededResponse.promise;
          await route.fulfill({ json: { items: [scenario.item], nextCursor: null } });
          supersededSettled.resolve();
          return;
        }
        await matchingResponse.promise;
      }
      const items = value === scenario.matching && !refreshed ? [scenario.item] : [];
      return route.fulfill({ json: { items, nextCursor: null } });
    });
    const now = new Date('2026-01-01T00:00:00Z');
    await page.clock.install({ time: now });
    await page.clock.pauseAt(new Date(now.getTime() + 1000));
    await page.goto(scenario.page);
    const filter = page.getByRole('combobox', { name: 'Show' });
    const feedback = page.locator('main .list-status[aria-live="polite"]');
    const cell = page.getByRole('cell', { name: scenario.cell, exact: true });
    const applied = 'Filter applied.';
    const empty = 'Filter applied. No items matched on load.';
    const expectVisibleResult = async (message: string) => {
      await expect(feedback).toHaveText(message);
      const text = page.locator('main').getByText(message, { exact: true });
      await expect(text).toBeVisible();
      await expect(text).toHaveCSS('clip-path', 'none');
    };

    try {
      await expect(feedback).toBeEmpty();
      await tabTo(page, filter);
      await page.keyboard.press('ArrowDown');
      await expect(filter).toHaveValue(scenario.matching);
      await expect(feedback).toHaveText('Loading…');
      matchingResponse.resolve();
      await expect(cell).toBeVisible();
      await expectVisibleResult(applied);
      await expect(filter).toBeFocused();

      if (scenario.live) {
        const changes = await feedback.evaluateHandle((element) => {
          const changes: MutationRecord[] = [];
          const observer = new MutationObserver((records) => changes.push(...records));
          observer.observe(element, { childList: true, characterData: true, subtree: true });
          return changes;
        });
        refreshed = true;
        await page.clock.fastForward(1500);
        await expect(cell).toHaveCount(0);
        await expect(page.getByText(scenario.emptyGuidance, { exact: true })).toBeVisible();
        await expectVisibleResult(applied);
        expect(await changes.evaluate((records) => records.length)).toBe(0);
        await changes.dispose();
        await expect(filter).toBeFocused();
      }

      await page.keyboard.press('ArrowDown');
      await expect(filter).toHaveValue(scenario.empty);
      await expect(page.getByText(scenario.emptyGuidance, { exact: true })).toBeVisible();
      await expectVisibleResult(empty);
      await expect(filter).toBeFocused();

      supersede = true;
      const requested = page.waitForRequest(
        (request) => new URL(request.url()).searchParams.get(scenario.parameter) === scenario.matching,
      );
      await page.keyboard.press('ArrowUp');
      await requested;
      await expect(feedback).toHaveText('Loading…');
      await page.keyboard.press('ArrowDown');
      await expectVisibleResult(empty);
      supersededResponse.resolve();
      await supersededSettled.promise;
      await expectVisibleResult(empty);
      await expect(cell).toHaveCount(0);
      await expect(filter).toBeFocused();
    } finally {
      matchingResponse.resolve();
      supersededResponse.resolve();
    }
  });
}

test('empty email delivery filters explain how to find or generate entries', async ({ page }) => {
  const management = '**/api/management/v1';
  await page.route(`${management}/me`, (route) =>
    route.fulfill({ json: { id: 'email-admin', displayName: 'Admin', isAdministrator: true } }),
  );
  let deliveriesExist = false;
  await page.route(`${management}/email-deliveries?*`, (route) => {
    const status = new URL(route.request().url()).searchParams.get('status');
    const items = deliveriesExist && status === null ? [receiptDelivery] : [];
    return route.fulfill({ json: { items, nextCursor: null } });
  });
  await page.goto('/email-deliveries');
  const filter = page.getByRole('combobox', { name: 'Show' });
  await expect(page.getByText('No email has failed. Nothing needs your attention.')).toBeVisible();
  for (const status of ['queued', 'sent']) {
    await filter.selectOption(status);
    await expect(
      page.getByText(`No ${status} email deliveries. Choose All deliveries under Show to view other statuses.`),
    ).toBeVisible();
  }
  await filter.selectOption({ label: 'All deliveries' });
  await expect(
    page.getByText(
      'There are no email deliveries yet. Inviting a member, requesting a password reset for an active account, or revoking a Staff Manager registration queues an email.',
    ),
  ).toBeVisible();
  deliveriesExist = true;
  await filter.selectOption('queued');
  await expect(page.getByText('No queued email deliveries.', { exact: false })).toBeVisible();
  await filter.selectOption({ label: 'All deliveries' });
  await expect(page.getByRole('cell', { name: receiptDelivery.recipient, exact: true })).toBeVisible();
});

test.describe('reflow at 320 CSS pixels', () => {
  test.use({ viewport: { width: 320, height: 480 } });

  const name = 'LongDisplayName'.repeat(8);
  const email = `${'a'.repeat(64)}@${'b'.repeat(63)}.example.org`;
  const fileName = `${'MatchRecording'.repeat(12)}.mkv`;
  const teamName = 'JuniorFootball'.repeat(8);
  const matchTitle = 'ChampionshipMatch'.repeat(10);
  const me = { id: randomUUID(), displayName: name, email, isAdministrator: true, notificationEmailsEnabled: true };

  test.beforeEach(async ({ page }) => {
    await page.route('**/api/management/v1/me', (route) => route.fulfill({ json: me }));
  });

  async function expectNoHorizontalScroll(container: Locator) {
    await expect
      .poll(() => container.evaluate((element) => element.scrollWidth - element.clientWidth))
      .toBeLessThanOrEqual(0);
  }

  async function expectReadable(text: Locator, contents: string) {
    await expect(text).toHaveText(contents);
    await text.scrollIntoViewIfNeeded();
    await expect(text).toBeInViewport();
    expect(
      await text.evaluate((element) => {
        const range = document.createRange();
        range.selectNodeContents(element);
        const clip = element.closest('dialog, [role="region"].table-wrap');
        const { left, right } = clip?.getBoundingClientRect() ?? {
          left: 0,
          right: document.documentElement.clientWidth,
        };
        return [...range.getClientRects()].every((rect) => rect.left >= left && rect.right <= right);
      }),
    ).toBe(true);
  }

  async function expectDialogReflows(dialog: Locator) {
    await expect(dialog).toBeVisible();
    await expectNoHorizontalScroll(dialog);
    await expect(dialog).toBeInViewport({ ratio: 1 });
  }

  async function expectPointerTarget(target: Locator) {
    await target.scrollIntoViewIfNeeded();
    await expect(target).toBeInViewport({ ratio: 1 });
    const bounds = await target.boundingBox();
    expect(bounds?.width).toBeGreaterThanOrEqual(24);
    expect(bounds?.height).toBeGreaterThanOrEqual(24);
  }

  test('invitation administrator access has a full-size checkbox and an activatable label', async ({ page }) => {
    await page.route('**/api/management/v1/members?*', (route) =>
      route.fulfill({ json: { items: [], nextCursor: null } }),
    );
    await page.goto('/members');
    const checkbox = page.getByRole('checkbox', { name: 'Administrator access' });
    await expectPointerTarget(checkbox);
    await page.getByText('Administrator access', { exact: true }).click();
    await expect(checkbox).toBeChecked();
    await tabTo(page, checkbox);
    await page.keyboard.press('Space');
    await expect(checkbox).not.toBeChecked();
    await expectNoHorizontalScroll(page.locator('html'));
  });

  test('password recovery and return links have full-size targets and work by keyboard', async ({ page }) => {
    await page.route('**/api/management/v1/me', (route) => route.fulfill({ status: 401 }));
    await page.goto('/sign-in');
    const recover = page.getByRole('link', { name: 'Forgot your password?' });
    await expectPointerTarget(recover);
    await expectNoHorizontalScroll(page.locator('html'));
    await keyboardPress(page, recover);
    await expect(page).toHaveURL(/\/recovery$/);
    const back = page.getByRole('link', { name: 'Back to sign in' });
    await expectPointerTarget(back);
    await expectNoHorizontalScroll(page.locator('html'));
    await keyboardPress(page, back);
    await expect(page).toHaveURL(/\/sign-in$/);
  });

  test('keeps the full shell identity and Settings form available', async ({ page }) => {
    await page.route('**/api/management/v1/me/notification-settings', (route) =>
      route.fulfill({ json: { ...me, notificationEmailsEnabled: false } }),
    );
    await page.goto('/settings');
    const header = page.getByRole('banner');
    const signOut = header.getByRole('button', { name: 'Sign out' });
    const identityLine = header.locator('p').filter({ has: page.getByRole('button', { name: 'Sign out' }) });
    await expectReadable(identityLine, `Signed in as ${name} Sign out`);
    await tabTo(page, signOut);
    await expect(signOut).toBeInViewport({ ratio: 1 });
    const main = page.getByRole('main');
    const identity = `Signed in as ${name} (${email}).`;
    await expectReadable(main.getByText(identity, { exact: true }), identity);

    const preference = main.getByRole('checkbox', { name: 'Send me notification emails' });
    await expectPointerTarget(preference);
    await main.getByText('Send me notification emails', { exact: true }).click();
    await expect(preference).not.toBeChecked();
    await main.getByText('Send me notification emails', { exact: true }).click();
    await expect(preference).toBeChecked();
    await tabTo(page, preference);
    await page.keyboard.press('Space');
    await expect(preference).not.toBeChecked();
    await keyboardPress(page, main.getByRole('button', { name: 'Save settings' }));
    await expect(main.getByText('Last confirmed preference: Off.')).toBeVisible();
    await expectNoHorizontalScroll(page.locator('html'));
  });

  test('keeps long filenames and analysis metadata readable outside tables', async ({ page }) => {
    const analysis = {
      ...receiptAnalysis,
      videoFileName: fileName,
      matchTitle,
      teamName,
      requestedByName: name,
    };
    await page.route(`**/api/management/v1/analyses/${analysis.id}`, (route) => route.fulfill({ json: analysis }));
    await page.goto(`/analyses/${analysis.id}`);

    const main = page.getByRole('main');
    await expectReadable(main.getByRole('heading', { name: fileName }), fileName);
    for (const value of [matchTitle, teamName, name]) {
      await expectReadable(main.getByText(value, { exact: true }), value);
    }
    await expect(main.getByRole('listitem')).toHaveText('Overlay video (100 bytes)');
    const back = main.getByRole('link', { name: 'Back to Processing' });
    await expectPointerTarget(back);
    await expectNoHorizontalScroll(page.locator('html'));
    await page.route('**/api/management/v1/analyses?*', (route) =>
      route.fulfill({ json: { items: [], nextCursor: null } }),
    );
    await keyboardPress(page, back);
    await expect(page).toHaveURL(/\/analyses$/);
  });

  test('keeps media confirmation, notices and background results readable and operable', async ({ page }) => {
    const video = { ...receiptVideo, originalFileName: fileName, matchTitle, teamName };
    let removed = false;
    await stubMediaList(page, video, () => removed);
    await page.route(`**/api/management/v1/videos/${video.id}?*`, (route) => {
      removed = true;
      return route.fulfill({
        status: 202,
        json: { status: 'completed', totalObjects: 1, remainingObjects: 0, discovering: false },
      });
    });
    await page.goto('/media');

    await keyboardPress(page, await mediaDeleteButton(page, video));
    const dialog = page.getByRole('dialog', { name: 'Delete video' });
    const message = `Delete ${fileName} of ${matchTitle} (${teamName})? Coaches lose access immediately. Any active analyses are withdrawn, and their jobs lose Platform access immediately. The video, its prepared copy and its artifacts are removed from storage in the background. This can't be undone.`;
    await expectDialogReflows(dialog);
    await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
    await page.keyboard.press('PageUp');
    await expect(dialog.getByRole('heading')).toBeInViewport({ ratio: 1 });
    await expectReadable(dialog.getByText(message, { exact: true }), message);
    const confirm = dialog.getByRole('button', { name: 'Delete video' });
    await tabTo(page, confirm);
    await expect(confirm).toBeInViewport({ ratio: 1 });
    await page.keyboard.press('Enter');
    await expect(dialog).toBeHidden();

    await expectReadable(
      page.getByRole('status'),
      `${fileName} was removed from coach access. Storage cleanup is queued.`,
    );
    const operations = page.getByRole('region', { name: 'Background operations' });
    const cleanup = `${fileName}: Storage cleanup complete.`;
    await expectReadable(operations.getByText(cleanup, { exact: true }), cleanup);
    const dismiss = operations.getByRole('button', { name: `Dismiss result for ${fileName}` });
    await tabTo(page, dismiss);
    await expect(dismiss).toBeInViewport({ ratio: 1 });
    await page.keyboard.press('Enter');
    await expect(operations).toBeHidden();
    await expectNoHorizontalScroll(page.locator('html'));
  });

  test('confines Staff Manager job history scrolling to a keyboard-accessible table', async ({ page }) => {
    const collection = '**/api/management/v1/staff-managers';
    const manager = {
      id: randomUUID(),
      displayName: name,
      contactEmail: email,
      status: 'active',
      registeredAt: receiptCreatedAt,
    };
    const attempt = {
      id: randomUUID(),
      jobId: randomUUID(),
      jobKind: 'detection',
      attemptNumber: 1,
      claimedAt: receiptCreatedAt,
      progressPercent: 40,
      result: 'failed',
      failureReason: 'The input video could not be read.',
    };
    const secret = 'a'.repeat(64);
    await page.route(`${collection}?*`, (route) => route.fulfill({ json: { items: [manager], nextCursor: null } }));
    await page.route(collection, (route) => route.fulfill({ status: 201, json: { ...manager, secret } }));
    await page.route(`${collection}/${manager.id}/attempts?*`, (route) =>
      route.fulfill({ json: { items: [attempt], nextCursor: null } }),
    );
    await page.goto('/staff-managers');

    await page.getByLabel('Name', { exact: true }).fill(name);
    await page.getByLabel('Contact email').fill(email);
    await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
    const credentials = page.getByRole('dialog', { name: `Secret for ${name}` });
    await expectDialogReflows(credentials);
    await expectReadable(credentials.getByRole('heading'), `Secret for ${name}`);
    const secretField = credentials.getByRole('textbox', { name: 'Secret' });
    await expect(secretField).toHaveValue(secret);
    await tabTo(page, secretField);
    await expect(secretField).toBeInViewport({ ratio: 1 });
    await keyboardPress(page, credentials.getByRole('button', { name: 'I have stored the secret' }));

    const opener = page.getByRole('button', { name: `Show jobs of ${name}` });
    await keyboardPress(page, opener);
    const jobs = page.getByRole('dialog', { name: `Jobs of ${name}` });
    await expectDialogReflows(jobs);
    await expectReadable(jobs.getByRole('heading'), `Jobs of ${name}`);
    const region = jobs.getByRole('region', { name: `Jobs claimed by ${name}` });
    const reason = region.getByRole('cell', { name: attempt.failureReason });
    await expect(reason).toHaveText(attempt.failureReason);
    await tabTo(page, region);
    await expect.poll(() => region.evaluate((element) => element.scrollWidth - element.clientWidth)).toBeGreaterThan(0);
    await page.keyboard.press('ArrowRight');
    await expect.poll(() => region.evaluate((element) => element.scrollLeft)).toBeGreaterThan(0);
    await expectReadable(reason, attempt.failureReason);
    await expectNoHorizontalScroll(jobs);
    await expectNoHorizontalScroll(page.locator('html'));
    const close = jobs.getByRole('button', { name: 'Close' });
    await tabTo(page, close);
    await expect(close).toBeInViewport({ ratio: 1 });
    await page.keyboard.press('Enter');
    await expect(opener).toBeFocused();
  });

  test('wraps long coach picker labels without losing the checkbox or form actions', async ({ page }) => {
    const team = { id: randomUUID(), name: teamName, archived: false, version: 1, coachAssignmentVersion: 1 };
    const member = { id: randomUUID(), displayName: name, email, status: 'active', isAdministrator: true, version: 1 };
    const collection = '**/api/management/v1/teams';
    await page.route(`${collection}?*`, (route) => route.fulfill({ json: { items: [team], nextCursor: null } }));
    await page.route(`${collection}/${team.id}`, (route) => route.fulfill({ json: team }));
    await page.route(`${collection}/${team.id}/coaches?*`, (route) =>
      route.fulfill({ json: { items: [], nextCursor: null } }),
    );
    await page.route('**/api/management/v1/members?*', (route) =>
      route.fulfill({ json: { items: [member], nextCursor: null } }),
    );
    await page.goto('/teams');
    const opener = page.getByRole('button', { name: `Edit coaches of ${teamName}` });
    await keyboardPress(page, opener);

    const dialog = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
    await expectDialogReflows(dialog);
    await expectReadable(dialog.getByRole('heading'), `Coaches of ${teamName}`);
    const label = `${name} (administrator)`;
    await expectReadable(dialog.getByText(label, { exact: true }), label);
    const checkbox = dialog.getByRole('checkbox', { name: label });
    await expectPointerTarget(checkbox);
    await dialog.getByText(label, { exact: true }).click();
    await expect(checkbox).toBeChecked();
    await dialog.getByText(label, { exact: true }).click();
    await expect(checkbox).not.toBeChecked();
    await tabTo(page, checkbox);
    await expect(checkbox).toBeInViewport({ ratio: 1 });
    await page.keyboard.press('Space');
    await expect(checkbox).toBeChecked();
    const save = dialog.getByRole('button', { name: 'Save coaches' });
    await expect(save).toBeEnabled();
    await tabTo(page, save);
    await expect(save).toBeInViewport({ ratio: 1 });
    await expectNoHorizontalScroll(dialog);
    await expectNoHorizontalScroll(page.locator('html'));
    await keyboardPress(page, dialog.getByRole('button', { name: 'Cancel' }));
    await expect(opener).toBeFocused();
  });
});

for (const scenario of [
  {
    page: '/media',
    list: '/videos',
    item: receiptVideo,
    mutation: `/videos/${receiptVideo.id}`,
    opener: 'Delete video Receipt.mkv of Home game',
    retry: 'Retry deletion Receipt.mkv of Home game',
    confirm: 'Delete video',
    caption: 'Videos of the club',
  },
  {
    page: '/analyses',
    list: '/analyses',
    item: receiptAnalysis,
    mutation: `/artifacts/${receiptArtifact.id}`,
    opener: 'Delete overlay video of Receipt.mkv',
    retry: 'Retry deletion overlay video of Receipt.mkv',
    confirm: 'Delete artifact',
    caption: 'Processing requests of the club',
  },
  {
    page: '/email-deliveries',
    list: '/email-deliveries',
    item: receiptDelivery,
    mutation: `/email-deliveries/${receiptDelivery.id}/retry`,
    opener: 'Retry email to receipt@example.org',
    retry: 'Retry submission email to receipt@example.org',
    confirm: null,
    caption: 'Email deliveries',
  },
]) {
  for (const denied of [false, true]) {
    for (const moveAway of [false, true]) {
      test(`automatic receipt ${denied ? 'denial' : 'acceptance'} preserves retry focus on ${scenario.page} (moved away: ${moveAway})`, async ({
        page,
      }) => {
        const prefix = '/api/management/v1';
        const email = scenario.confirm === null;
        const complete = { status: 'completed', totalObjects: 1, remainingObjects: 0 };
        let operationId: string | null = null;
        let submissions = 0;
        let settle = false;
        const receiptPath = () =>
          email ? `/email-deliveries/${receiptDelivery.id}/retries/${operationId}` : `/media-deletions/${operationId}`;
        await page.route(`**${prefix}/**`, (route) => {
          const url = new URL(route.request().url());
          const path = url.pathname.slice(prefix.length);
          if (path === '/me') {
            return route.fulfill({
              json: { id: 'receipt-admin', displayName: 'Receipt administrator', isAdministrator: true },
            });
          }
          if (path === scenario.list) {
            return route.fulfill({ json: { items: [scenario.item], nextCursor: null } });
          }
          if (path === scenario.mutation && route.request().method() === (email ? 'POST' : 'DELETE')) {
            submissions++;
            operationId = url.searchParams.get('operationId');
            return route.fulfill({ status: 502 });
          }
          if (operationId !== null && path === receiptPath()) {
            if (!settle) return route.fulfill({ status: 404 });
            if (denied) return route.fulfill({ status: 403 });
            return route.fulfill({ json: email ? { status: 'queued' } : { id: operationId, ...complete } });
          }
          throw new Error(`Unexpected receipt request: ${route.request().method()} ${path}`);
        });
        const now = new Date('2026-01-01T00:00:00Z');
        await page.clock.install({ time: now });
        await page.clock.pauseAt(new Date(now.getTime() + 1000));
        await page.goto(scenario.page);
        const opener = page.getByRole('button', { name: scenario.opener, exact: true });
        await opener.waitFor();
        const pollDelay = 5000;
        await page.evaluate((delay) => {
          const browser: Window = window;
          const schedule = browser.setTimeout.bind(browser);
          const cancel = browser.clearTimeout.bind(browser);
          const pending = new Set<number>();
          const markPending = () => {
            document.documentElement.toggleAttribute('data-fixture-poll-pending', pending.size > 0);
          };
          // Request deadlines share the poll delay, but are cleared before the UI shows their result.
          browser.setTimeout = (handler, ms, ...args: unknown[]) => {
            if (ms !== delay || typeof handler !== 'function') return schedule(handler, ms, ...args);
            const id = schedule(() => {
              pending.delete(id);
              markPending();
              handler(...args);
            }, ms);
            pending.add(id);
            markPending();
            return id;
          };
          browser.clearTimeout = (id) => {
            if (id !== undefined && pending.delete(id)) markPending();
            cancel(id);
          };
        }, pollDelay);
        const pollReceipt = async (status: number) => {
          // The receipt poll's passive effect can run after the UI has rendered its feedback.
          await expect(page.locator('html')).toHaveAttribute('data-fixture-poll-pending', '');
          const [response] = await Promise.all([
            page.waitForResponse((response) => new URL(response.url()).pathname === `${prefix}${receiptPath()}`),
            page.clock.runFor(pollDelay),
          ]);
          expect(response.status()).toBe(status);
        };
        await keyboardPress(page, opener);
        if (scenario.confirm !== null) {
          await keyboardPress(page, page.getByRole('dialog').getByRole('button', { name: scenario.confirm }));
        }
        await expect(page.getByText(/The Platform did not confirm the request/)).toBeVisible();
        if (!email) await expect(opener).toBeVisible();
        await pollReceipt(404);
        const retry = page.getByRole('button', { name: scenario.retry, exact: true });
        await expect(retry).toBeEnabled();

        await tabTo(page, retry);
        const elsewhere = page.getByRole('button', { name: 'Sign out' });
        if (moveAway) await tabTo(page, elsewhere);
        await expect(moveAway ? elsewhere : retry).toBeFocused();
        settle = true;
        await pollReceipt(denied ? 403 : 200);

        const background = page.getByRole('region', { name: 'Background operations' });
        await expect(
          background.getByText(
            denied ? /You don’t have permission/ : email ? /Queued for delivery/ : /Storage cleanup complete/,
          ),
        ).toBeVisible();
        await expect(retry).toHaveCount(0);
        const landmark = email
          ? page.getByRole('combobox', { name: 'Show' })
          : scenario.page === '/media' && !denied
            ? page.getByText('There are no videos yet. Coaches upload them with the Client.')
            : page.getByText(scenario.caption, { exact: true });
        await expect(moveAway ? elsewhere : landmark).toBeFocused();
        expect(submissions).toBe(1);
      });
    }
  }
}

test.describe('explicit list reads overlapping operation reloads', () => {
  for (const scenario of [
    {
      path: '/media',
      endpoint: '/videos',
      caption: 'Videos of the club',
      original: receiptVideo,
      originalCell: receiptVideo.originalFileName,
      fresh: { ...receiptVideo, id: 'fresh-video', originalFileName: 'Fresh video.mkv' },
      freshCell: 'Fresh video.mkv',
      more: { ...receiptVideo, id: 'more-video', originalFileName: 'More video.mkv' },
      moreCell: 'More video.mkv',
      resourceId: receiptVideo.id,
    },
    {
      path: '/analyses',
      endpoint: '/analyses',
      caption: 'Processing requests of the club',
      original: receiptAnalysis,
      originalCell: receiptAnalysis.videoFileName,
      fresh: { ...receiptAnalysis, matchTitle: 'Fresh fixture', artifacts: [] },
      freshCell: 'Fresh fixture',
      more: { ...receiptAnalysis, id: 'more-analysis', videoFileName: 'More analysis.mkv', artifacts: [] },
      moreCell: 'More analysis.mkv',
      resourceId: receiptArtifact.id,
    },
    {
      path: '/email-deliveries',
      endpoint: '/email-deliveries',
      caption: 'Email deliveries',
      original: receiptDelivery,
      originalCell: receiptDelivery.recipient,
      fresh: { ...receiptDelivery, id: 'fresh-email', recipient: 'fresh@example.org' },
      freshCell: 'fresh@example.org',
      more: { ...receiptDelivery, id: 'more-email', recipient: 'more@example.org' },
      moreCell: 'more@example.org',
      resourceId: receiptDelivery.id,
    },
  ]) {
    for (const action of ['Load more', 'Try again'] as const) {
      test(`${scenario.caption}: ${action} survives a tracked operation reload`, async ({ page }) => {
        const email = scenario.path === '/email-deliveries';
        const append = action === 'Load more';
        const fails = (append && scenario.path === '/media') || (!append && email);
        const error = 'The list is unavailable. Try again.';
        const prefix = '/api/management/v1';
        const operationId = 'tracked-operation';
        const receipt = email
          ? `/email-deliveries/${scenario.resourceId}/retries/${operationId}`
          : `/media-deletions/${operationId}`;
        const operation = email
          ? { kind: 'email', id: scenario.resourceId, retryId: operationId, status: 'queued', label: 'Tracked email' }
          : { kind: 'media', id: operationId, resourceId: scenario.resourceId, label: 'Tracked deletion' };
        const started = deferred();
        const stale = deferred();
        const rebased = deferred();
        const fresh = deferred();
        const staleSettled = deferred();
        let reads = 0;
        const cursors: (string | null)[] = [];
        const now = new Date('2026-01-01T00:00:00Z');
        await page.clock.install({ time: now });
        await page.clock.pauseAt(new Date(now.getTime() + 1000));
        await page.addInitScript(
          ({ operation, confirmBy, email }) =>
            sessionStorage.setItem(
              'herberger.management.operations.overlap-admin',
              JSON.stringify([email ? operation : { ...operation, confirmBy }]),
            ),
          { operation, confirmBy: now.getTime() + 10_000, email },
        );
        await page.route(`**${prefix}/**`, async (route) => {
          const url = new URL(route.request().url());
          const path = url.pathname.slice(prefix.length);
          if (path === '/me') {
            return route.fulfill({ json: { id: 'overlap-admin', displayName: 'Admin', isAdministrator: true } });
          }
          if (path === receipt) {
            return route.fulfill({
              json: email
                ? { status: 'sent' }
                : { id: operationId, status: 'completed', totalObjects: 1, remainingObjects: 0 },
            });
          }
          if (path !== scenario.endpoint) throw new Error(`Unexpected overlap request: ${path}`);
          const cursor = url.searchParams.get('cursor');
          cursors.push(cursor);
          switch (++reads) {
            case 1:
              return append
                ? route.fulfill({ json: { items: [scenario.original], nextCursor: 'old' } })
                : route.fulfill({ status: 503, json: { title: error } });
            case 2:
              started.resolve();
              try {
                await stale.promise;
                return await route.fulfill({ json: { items: [scenario.original], nextCursor: null } });
              } finally {
                staleSettled.resolve();
              }
            case 3:
              rebased.resolve();
              await fresh.promise;
              if (fails && !append) return route.fulfill({ status: 503, json: { title: error } });
              break;
            case 4:
              if (fails && append) return route.fulfill({ status: 503, json: { title: error } });
              break;
          }
          return route.fulfill({
            json:
              cursor === 'fresh'
                ? { items: [scenario.more], nextCursor: null }
                : { items: [scenario.fresh], nextCursor: append ? 'fresh' : null },
          });
        });

        try {
          await page.goto(scenario.path);
          const list = page.getByRole('region', { name: scenario.caption });
          const status = list.locator('.list-status[aria-live="polite"]');
          const button = list.getByRole('button', { name: action, exact: true });
          await button.waitFor();
          await keyboardPress(page, button);
          await started.promise;
          const pending = list.getByRole('button', { name: append ? 'Loading…' : 'Retrying…', exact: true });
          await expect(pending).toBeFocused();
          await expect(pending).toHaveAttribute('aria-disabled', 'true');

          await page.clock.runFor(1000);
          await rebased.promise;
          await expect(pending).toBeFocused();
          await expect(status).toHaveText('Loading…');
          fresh.resolve();
          if (fails) {
            const retry = list.getByRole('button', { name: append ? 'Retry loading more' : 'Try again' });
            await expect(list.getByRole('alert')).toHaveText(error);
            await expect(retry).toBeFocused();
            await page.keyboard.press('Enter');
          }

          const completion = append ? '1 more item loaded. 2 shown. No more items.' : 'List loaded.';
          await expect(status).toHaveText(completion);
          await expect(status).toBeVisible();
          await expect(list.getByText(completion, { exact: true })).toHaveCount(1);
          await expect(list.getByRole('cell', { name: scenario.freshCell, exact: true })).toBeVisible();
          await expect(
            append ? list.getByRole('row').filter({ hasText: scenario.moreCell }) : list.locator('caption'),
          ).toBeFocused();

          stale.resolve();
          await staleSettled.promise;
          await expect(status).toHaveText(completion);
          if (scenario.path === '/analyses') {
            await expect(list.getByRole('button', { name: /delete overlay video/i })).toHaveCount(0);
          } else {
            await expect(list.getByRole('cell', { name: scenario.originalCell, exact: true })).toHaveCount(0);
          }
          expect(cursors).toEqual(
            append ? [null, 'old', null, 'fresh', ...(fails ? [null, 'fresh'] : [])] : Array(fails ? 4 : 3).fill(null),
          );
        } finally {
          stale.resolve();
          fresh.resolve();
        }
      });
    }
  }
});

for (const trigger of ['tracked receipt', 'rejected deletion'] as const) {
  test(`Processing resumes polling after an ordinary reload fails: ${trigger}`, async ({ page }) => {
    const tracked = trigger === 'tracked receipt';
    const prefix = '/api/management/v1';
    const operationId = 'ordinary-artifact-deletion';
    const reloadError = 'Processing requests could not be loaded. Try again.';
    const rejection = 'Someone else changed this record. Reload it and try again.';
    const first = { ...receiptAnalysis, stage: 'rendering' };
    const second = {
      ...first,
      id: 'other-analysis',
      videoFileName: 'Other.mkv',
      artifacts: [{ ...receiptArtifact, id: 'other-artifact' }],
    };
    const latest = { ...second, id: 'new-rendering', videoFileName: 'Newly rendering.mkv', artifacts: [] };
    const reads: { stage: string | null; cursor: string | null }[] = [];
    let receiptChecks = 0;
    let deletions = 0;

    const now = new Date('2026-01-01T00:00:00Z');
    await page.clock.install({ time: now });
    await page.clock.pauseAt(new Date(now.getTime() + 1000));
    if (tracked) {
      await page.addInitScript(
        ({ id, resourceId, confirmBy }) =>
          sessionStorage.setItem(
            'herberger.management.operations.reload-admin',
            JSON.stringify([{ kind: 'media', id, resourceId, label: 'Tracked artifact deletion', confirmBy }]),
          ),
        { id: operationId, resourceId: receiptArtifact.id, confirmBy: now.getTime() + 10_000 },
      );
    }
    await page.route(`**${prefix}/**`, (route) => {
      const url = new URL(route.request().url());
      const path = url.pathname.slice(prefix.length);
      if (path === '/me') {
        return route.fulfill({ json: { id: 'reload-admin', displayName: 'Admin', isAdministrator: true } });
      }
      if (path === `/media-deletions/${operationId}` && tracked) {
        receiptChecks++;
        return route.fulfill({ json: { id: operationId, status: 'completed', totalObjects: 1, remainingObjects: 0 } });
      }
      if (path === `/artifacts/${receiptArtifact.id}` && route.request().method() === 'DELETE' && !tracked) {
        deletions++;
        return route.fulfill({
          status: 409,
          contentType: 'application/problem+json',
          json: {
            type: 'https://herberger.app/problems/conflict',
            title: 'This change conflicts with the current state.',
            status: 409,
            detail: rejection,
          },
        });
      }
      if (path !== '/analyses') throw new Error(`Unexpected Processing request: ${path}`);
      reads.push({ stage: url.searchParams.get('stage'), cursor: url.searchParams.get('cursor') });
      switch (reads.length) {
        case 1:
          return route.fulfill({ json: { items: [], nextCursor: null } });
        case 2:
          return route.fulfill({ json: { items: [first, second], nextCursor: 'old-cursor' } });
        case 3:
          return route.fulfill({ status: 503, json: { title: reloadError } });
        case 4:
          return route.fulfill({ json: { items: [latest], nextCursor: tracked ? 'fresh-cursor' : null } });
        default:
          throw new Error(`Unexpected page read: ${url.search}`);
      }
    });

    await page.goto('/analyses');
    const list = page.getByRole('region', { name: 'Processing requests of the club' });
    const filter = page.getByRole('combobox', { name: 'Show' });
    await expect(list.getByText(/Nothing has been processed yet/)).toBeVisible();
    await tabTo(page, filter);
    await page.keyboard.press('r');
    await expect(list.getByRole('cell', { name: first.videoFileName, exact: true })).toBeVisible();
    const more = list.getByRole('button', { name: 'Load more' });
    await expect(more).toBeVisible();

    if (tracked) {
      await tabTo(page, list.getByRole('button', { name: 'Delete overlay video of Other.mkv' }));
      await page.clock.runFor(1000);
    } else {
      await keyboardPress(page, list.getByRole('button', { name: 'Delete overlay video of Receipt.mkv' }));
      const dialog = page.getByRole('dialog', { name: 'Delete artifact' });
      await keyboardPress(page, dialog.getByRole('button', { name: 'Delete artifact' }));
      await expect(dialog).toBeHidden();
      await expect(page.getByText(rejection, { exact: true })).toBeVisible();
    }
    const error = list.getByRole('alert');
    const retry = list.getByRole('button', { name: 'Try again' });
    await expect(error).toHaveText(reloadError);
    await expect(tracked ? list : page.getByRole('heading', { name: 'Processing status' })).toBeFocused();
    await expect(retry).toBeEnabled();
    await tabTo(page, retry);

    await page.clock.runFor(1500);
    const newRow = list.getByRole('row').filter({ hasText: latest.videoFileName });
    await expect(newRow.getByRole('cell', { name: 'Rendering', exact: true })).toBeVisible();
    await expect(list.getByRole('cell', { name: first.videoFileName, exact: true })).toHaveCount(0);
    await expect(error).toHaveCount(0);
    await expect(retry).toHaveCount(0);
    await expect(list.locator('caption')).toBeFocused();
    await expect(list.locator('.list-status[aria-live="polite"]')).toBeEmpty();
    await expect(filter).toHaveValue('rendering');
    await expect(more).toHaveCount(tracked ? 1 : 0);
    expect(reads).toEqual([
      { stage: null, cursor: null },
      ...Array.from({ length: 3 }, () => ({ stage: 'rendering', cursor: null })),
    ]);
    expect(receiptChecks).toBe(tracked ? 1 : 0);
    expect(deletions).toBe(tracked ? 0 : 1);
  });

  test(`Processing resumes polling after a paging rebuild fails: ${trigger}`, async ({ page }) => {
    const tracked = trigger === 'tracked receipt';
    const prefix = '/api/management/v1';
    const operationId = 'tracked-artifact-deletion';
    const pagingError = 'More processing requests could not be loaded. Try again.';
    const rejection = 'Someone else changed this record. Reload it and try again.';
    const first = { ...receiptAnalysis, stage: 'rendering' };
    const second = { ...first, id: 'older-rendering', videoFileName: 'Older rendering.mkv', artifacts: [] };
    const newest = { ...second, id: 'new-rendering', videoFileName: 'Newly rendering.mkv' };
    const stale = deferred();
    const started = deferred();
    const rebuild = deferred();
    const rebuilding = deferred();
    const reads: { stage: string | null; cursor: string | null }[] = [];
    let receiptChecks = 0;
    let deletions = 0;

    const now = new Date('2026-01-01T00:00:00Z');
    await page.clock.install({ time: now });
    await page.clock.pauseAt(new Date(now.getTime() + 1000));
    if (tracked) {
      await page.addInitScript(
        ({ id, resourceId, confirmBy }) =>
          sessionStorage.setItem(
            'herberger.management.operations.rebase-admin',
            JSON.stringify([{ kind: 'media', id, resourceId, label: 'Tracked artifact deletion', confirmBy }]),
          ),
        { id: operationId, resourceId: receiptArtifact.id, confirmBy: now.getTime() + 10_000 },
      );
    }
    await page.route(`**${prefix}/**`, async (route) => {
      const url = new URL(route.request().url());
      const path = url.pathname.slice(prefix.length);
      if (path === '/me') {
        return route.fulfill({ json: { id: 'rebase-admin', displayName: 'Admin', isAdministrator: true } });
      }
      if (path === `/media-deletions/${operationId}` && tracked) {
        receiptChecks++;
        return route.fulfill({ json: { id: operationId, status: 'completed', totalObjects: 1, remainingObjects: 0 } });
      }
      if (path === `/artifacts/${receiptArtifact.id}` && route.request().method() === 'DELETE' && !tracked) {
        deletions++;
        return route.fulfill({
          status: 409,
          contentType: 'application/problem+json',
          json: {
            type: 'https://herberger.app/problems/conflict',
            title: 'This change conflicts with the current state.',
            status: 409,
            detail: rejection,
          },
        });
      }
      if (path !== '/analyses') throw new Error(`Unexpected Processing request: ${path}`);
      const stage = url.searchParams.get('stage');
      const cursor = url.searchParams.get('cursor');
      reads.push({ stage, cursor });
      switch (reads.length) {
        case 1:
          return route.fulfill({ json: { items: [], nextCursor: null } });
        case 2:
          return route.fulfill({ json: { items: [first], nextCursor: 'second' } });
        case 3:
          return route.fulfill({ json: { items: [second], nextCursor: 'invalidated' } });
        case 4:
          started.resolve();
          await stale.promise;
          return route.fulfill({ json: { items: [], nextCursor: null } });
        case 5:
          rebuilding.resolve();
          await rebuild.promise;
          return route.fulfill({ status: 503, json: { title: pagingError } });
        case 6:
          return route.fulfill({ json: { items: [first], nextCursor: 'fresh-second' } });
        case 7:
          return route.fulfill({ json: { items: [newest], nextCursor: tracked ? 'fresh-third' : null } });
        default:
          throw new Error(`Unexpected page read: ${url.search}`);
      }
    });

    try {
      await page.goto('/analyses');
      const list = page.getByRole('region', { name: 'Processing requests of the club' });
      const filter = page.getByRole('combobox', { name: 'Show' });
      await expect(list.getByText(/Nothing has been processed yet/)).toBeVisible();
      await tabTo(page, filter);
      await page.keyboard.press('r');
      await expect(filter).toHaveValue('rendering');
      const more = list.getByRole('button', { name: 'Load more' });
      await keyboardPress(page, more);
      const oldRow = list.getByRole('row').filter({ hasText: second.videoFileName });
      await expect(oldRow).toBeVisible();
      await expect(more).toBeFocused();
      await page.keyboard.press('Enter');
      await started.promise;
      const pending = list.getByRole('button', { name: 'Loading…' });
      await expect(pending).toBeFocused();

      if (tracked) {
        await page.clock.runFor(1000);
      } else {
        await keyboardPress(page, list.getByRole('button', { name: `Delete overlay video of ${first.videoFileName}` }));
        const dialog = page.getByRole('dialog', { name: 'Delete artifact' });
        await keyboardPress(page, dialog.getByRole('button', { name: 'Delete artifact' }));
        await expect(dialog).toBeHidden();
        await expect(page.getByText(rejection, { exact: true })).toBeVisible();
        await tabTo(page, pending);
      }
      await rebuilding.promise;
      rebuild.resolve();
      const error = list.getByRole('alert');
      const retry = list.getByRole('button', { name: 'Retry loading more' });
      const status = list.locator('.list-status[aria-live="polite"]');
      await expect(error).toHaveText(pagingError);
      await expect(retry).toBeFocused();
      await expect(retry).toBeEnabled();
      await expect(oldRow).toBeVisible();
      await expect(list.getByRole('cell', { name: first.videoFileName, exact: true })).toBeVisible();

      await expect
        .poll(async () => {
          if (reads.length < 7) await page.clock.runFor(1500);
          return reads.length;
        })
        .toBe(7);
      const newRow = list.getByRole('row').filter({ hasText: newest.videoFileName });
      await expect(newRow.getByRole('cell', { name: 'Rendering', exact: true })).toBeVisible();
      await expect(oldRow).toHaveCount(0);
      await expect(filter).toHaveValue('rendering');
      await expect(error).toHaveText(pagingError);
      await expect(retry).toBeFocused();
      await expect(status).toBeEmpty();
      expect(reads).toEqual([
        { stage: null, cursor: null },
        ...[null, 'second', 'invalidated', null, null, 'fresh-second'].map((cursor) => ({
          stage: 'rendering',
          cursor,
        })),
      ]);
      expect(receiptChecks).toBe(tracked ? 1 : 0);
      expect(deletions).toBe(tracked ? 0 : 1);
    } finally {
      stale.resolve();
      rebuild.resolve();
    }
  });
}

for (const administratorSession of [true, false]) {
  const heading = administratorSession ? 'Teams' : 'No permission';
  test(`keyboard focus follows an unavailable session check back to ${heading}`, async ({ page }) => {
    let checks = 0;
    let signOutPosts = 0;
    await page.route('**/api/management/v1/teams?*', (route) => route.fulfill({ json: { items: [] } }));
    await page.route('**/api/management/v1/me', (route) => {
      if ([2, 3].includes(++checks)) return route.fulfill({ status: 503 });
      return administratorSession
        ? route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } })
        : route.fulfill({ status: 403 });
    });
    await page.route('**/api/management/v1/auth/sign-out', (route) => {
      expect(route.request().method()).toBe('POST');
      signOutPosts++;
      return route.fulfill({ status: 502 });
    });

    await page.goto('/teams');
    const restoredHeading = page.getByRole('heading', { name: heading, exact: true });
    await expect(restoredHeading).toBeVisible();
    await keyboardPress(page, page.getByRole('button', { name: 'Sign out' }));
    await expect(page.getByRole('heading', { name: 'Session unavailable' })).toBeFocused();
    const retry = page.getByRole('button', { name: 'Try again' });
    await keyboardPress(page, retry);
    await expect.poll(() => checks).toBe(3);
    await expect(retry).toBeFocused();
    await expect(retry).toBeEnabled();
    await page.keyboard.press('Enter');
    await expect(restoredHeading).toBeFocused();
    await expect(page).toHaveURL(/\/teams$/);
    expect(signOutPosts).toBe(1);
    expect(checks).toBe(4);
  });
}

for (const moveAway of [false, true]) {
  test(`checking the saved preference restores focus only when displaced (moved away: ${moveAway})`, async ({
    page,
  }) => {
    const me = { id: 'admin', email: administrator.email, displayName: 'Admin', isAdministrator: true };
    const preference = page.getByRole('checkbox', { name: 'Send me notification emails' });
    const save = page.getByRole('button', { name: 'Save settings' });
    const check = page.getByRole('button', { name: 'Check saved preference' });
    const checking = page.getByRole('button', { name: 'Checking saved preference…' });
    const pendingAnnouncement = page.locator('form [aria-live="polite"]');
    let checks = 0;
    let saves = 0;
    let releaseCheck!: () => void;
    const finalCheck = new Promise<void>((resolve) => {
      releaseCheck = resolve;
    });
    await page.route('**/api/management/v1/me/notification-settings', (route) => {
      expect(route.request().method()).toBe('PATCH');
      saves++;
      return route.fulfill({ status: 502 });
    });
    await page.route('**/api/management/v1/me', async (route) => {
      const lookup = ++checks;
      if (lookup === 2 || lookup === 3) return route.fulfill({ status: 503 });
      if (lookup === 5) await finalCheck;
      return route.fulfill({ json: { ...me, notificationEmailsEnabled: lookup !== 5 } });
    });

    await page.goto('/settings');
    await tabTo(page, preference);
    await page.keyboard.press('Space');
    await keyboardPress(page, save);
    await expect(page.getByRole('alert')).toContainText('The saved preference could not be checked.');
    await keyboardPress(page, check);
    await expect.poll(() => checks).toBe(3);
    await expect(check).toBeFocused();
    await expect(check).toBeEnabled();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('alert')).toContainText('The saved preference does not match your submission.');
    await expect(check).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(checking).toBeFocused();
    try {
      await expect(pendingAnnouncement).toHaveText('Checking saved preference…');
      await page.keyboard.press('Enter');
      if (moveAway) await tabTo(page, preference);
    } finally {
      releaseCheck();
    }
    await expect(page.getByText('You will no longer receive notification emails.')).toBeVisible();
    await expect(pendingAnnouncement).toBeEmpty();
    await expect(check).toHaveCount(0);
    await expect(save).toBeEnabled();
    await expect(moveAway ? preference : save).toBeFocused();
    expect(saves).toBe(1);
    expect(checks).toBe(5);
  });
}

for (const [path, title] of [
  ['/invitations/test-token', 'Activate your account'],
  ['/recovery', 'Reset your password'],
  ['/recovery/test-token', 'Choose a new password'],
  [unknownManagementPath, 'Page not found'],
]) {
  test(`direct entry to ${title} starts keyboard navigation at the skip link`, async ({ page }) => {
    if (path === unknownManagementPath) {
      await page.route(`${managementApi}/me`, (route) => route.fulfill({ status: 401 }));
    }
    await openManagementDocument(page, path, title);
    const main = page.getByRole('main');
    if (path === unknownManagementPath) {
      await expect(
        main.getByRole('link', { name: 'Sign in', exact: true }),
        'Signed-out fixture rendered',
      ).toBeVisible();
    }
    await page.keyboard.press('Tab');
    await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(main).toBeFocused();
  });
}

test('in-app recovery navigation focuses the destination heading', async ({ page }) => {
  await page.goto('/sign-in');
  await keyboardPress(page, page.getByRole('link', { name: 'Forgot your password?' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Reset your password' })).toBeFocused();
  await keyboardPress(page, page.getByRole('link', { name: 'Back to sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
});

const redirectAdmin = { id: 'redirect-admin', displayName: 'Admin', isAdministrator: true };
for (const [path, session, destination, title] of [
  ['/', 200, '/members', 'Members'],
  ['/', 401, '/sign-in', 'Sign in'],
  ['/members', 401, '/sign-in', 'Sign in'],
  ['/teams', 401, '/sign-in', 'Sign in'],
  ['/media', 401, '/sign-in', 'Sign in'],
  ['/analyses', 401, '/sign-in', 'Sign in'],
  ['/analyses/direct-analysis', 401, '/sign-in', 'Sign in'],
  ['/staff-managers', 401, '/sign-in', 'Sign in'],
  ['/email-deliveries', 401, '/sign-in', 'Sign in'],
  ['/access-denials', 401, '/sign-in', 'Sign in'],
  ['/settings', 401, '/sign-in', 'Sign in'],
  ['/sign-in', 200, '/members', 'Members'],
  ['/sign-in', 403, '/members', 'No permission'],
] as const) {
  test(`initial redirect from ${path} (session ${session}) keeps the skip link first`, async ({ page }) => {
    await page.route('**/api/management/v1/me', (route) =>
      session === 200 ? route.fulfill({ json: redirectAdmin }) : route.fulfill({ status: session }),
    );
    await page.route('**/api/management/v1/members?*', (route) => route.fulfill({ json: { items: [] } }));
    await page.goto(path);
    await expect(page).toHaveURL(new URL(destination, baseURL).href);
    await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('main')).toBeFocused();
  });
}

test('signing in from a redirected deep link and signing out focus the destination headings', async ({ page }) => {
  let signedIn = false;
  const sessionStarted = deferred();
  const confirmSession = deferred();
  await page.route('**/api/management/v1/me', async (route) => {
    if (!signedIn) return route.fulfill({ status: 401 });
    sessionStarted.resolve();
    await confirmSession.promise;
    return route.fulfill({ json: redirectAdmin });
  });
  await page.route('**/api/management/v1/auth/sign-in', (route) => {
    signedIn = true;
    return route.fulfill({ status: 204 });
  });
  await page.route('**/api/management/v1/auth/sign-out', (route) => {
    signedIn = false;
    return route.fulfill({ status: 204 });
  });
  await page.route('**/api/management/v1/analyses/receipt-analysis', (route) =>
    route.fulfill({ json: receiptAnalysis }),
  );
  await page.goto('/analyses/receipt-analysis');
  try {
    await submitSignIn(page, administrator.email, administrator.password);
    await sessionStarted.promise;
    await expect(page.getByRole('button', { name: 'Signing in…' })).toBeDisabled();
    await expect(page).toHaveURL(new URL('/sign-in', baseURL).href);
    await expect(page.getByRole('navigation', { name: 'Administration' })).toHaveCount(0);
  } finally {
    confirmSession.resolve();
  }
  await expect(page).toHaveURL(new URL('/analyses/receipt-analysis', baseURL).href);
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  await keyboardPress(page, page.getByRole('button', { name: 'Sign out' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
});

// Quarantined in #10 until live keyboard sign-in is stable in the full suite.
test.fixme('an administrator signs in, invites, assigns, revokes and archives using only the keyboard', async ({
  page,
}) => {
  const suffix = randomUUID().slice(0, 8);
  const memberEmail = `erin.${suffix}@e2e.example.org`;
  const memberName = `Erin ${suffix}`;
  const teamName = `U15 ${suffix}`;

  await page.goto('/sign-in');
  await keyboardFill(page, page.getByLabel('Email address'), administrator.email);
  await keyboardFill(page, page.getByLabel('Password'), administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeFocused();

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
  await expect(page.getByRole('status')).toHaveText(`Invitation email queued for ${memberEmail}.`);

  await keyboardPress(page, page.getByRole('link', { name: 'Teams' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Teams' })).toBeFocused();
  await keyboardFill(page, page.getByLabel('Team name'), teamName);
  await keyboardPress(page, page.getByRole('button', { name: 'Create team' }));
  await expect(page.getByRole('status')).toHaveText(`${teamName} is created.`);

  await keyboardPress(page, page.getByRole('button', { name: `Edit coaches of ${teamName}` }));
  const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
  await tabTo(page, coaches.getByLabel(coach.displayName));
  await page.keyboard.press('Space');
  await tabTo(page, coaches.getByLabel(memberName));
  await page.keyboard.press('Space');
  await keyboardPress(page, coaches.getByRole('button', { name: 'Save coaches' }));
  await expect(page.getByRole('status')).toHaveText(`The coaches of ${teamName} are saved.`);
  await keyboardPress(page, page.getByRole('button', { name: `Edit coaches of ${teamName}` }));
  await expect(coaches.getByLabel(coach.displayName)).toBeChecked();
  await keyboardPress(page, coaches.getByRole('button', { name: 'Cancel' }));

  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('button', { name: `Revoke access for ${memberName}` }));
  const revoke = page.getByRole('dialog', { name: 'Revoke access' });
  await expect(revoke.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, revoke.getByRole('button', { name: 'Revoke access' }));
  await expect(page.getByRole('status')).toHaveText(`${memberName}’s access is revoked.`);
  await expect(page.getByRole('heading', { name: 'All members' })).toBeFocused();
  await tabTo(page, page.getByRole('button', { name: `Invite again ${memberName}` }));
  await page.keyboard.press('Enter');
  await expect(page.getByRole('status')).toHaveText(`A new invitation email for ${memberName} is queued.`);
  await expect(page.getByRole('button', { name: `Grant administrator access for ${memberName}` })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: `Revoke access for ${memberName}` })).toBeFocused();

  await keyboardPress(page, page.getByRole('link', { name: 'Teams' }));
  const archiveOpener = page.getByRole('button', { name: `Archive team ${teamName}` });
  await keyboardPress(page, archiveOpener);
  const archive = page.getByRole('dialog', { name: 'Archive team' });
  await expect(archive.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(archiveOpener).toBeFocused();
  await page.keyboard.press('Enter');
  await keyboardPress(page, archive.getByRole('button', { name: 'Archive team' }));
  await expect(archive).toBeHidden();
  await expect(page.getByRole('status')).toHaveText(`${teamName} is archived.`);
  await expect(page.getByRole('heading', { name: 'All teams' })).toBeFocused();
});

for (const focus of ['removed', 'surviving', 'filter', 'last row'] as const) {
  test(`a live processing list refresh respects keyboard focus (${focus})`, async ({ page }) => {
    await stubAdministrator(page);
    const at = '2026-01-01T10:00:00Z';
    const analysis = (file: string): ManagedAnalysis => ({
      id: randomUUID(),
      videoId: randomUUID(),
      videoFileName: file,
      matchId: randomUUID(),
      matchTitle: 'Friendly',
      teamName: 'U15',
      requestedByName: 'Coach',
      stage: 'completed',
      stageChangedAt: at,
      createdAt: at,
      artifacts: [{ id: randomUUID(), kind: 'render', sizeBytes: 100, createdAt: at, version: 1 }],
    });
    const leaving = analysis('leaving.mp4');
    const staying = analysis('staying.mp4');
    const initial = focus === 'last row' ? [leaving] : [leaving, staying];
    let items = initial;
    await page.route('**/api/management/v1/analyses?**', (route) =>
      route.fulfill({ json: { items, nextCursor: null } }),
    );
    await page.clock.install();
    await page.goto('/analyses');
    const filter = page.getByRole('combobox', { name: 'Show' });
    await tabTo(page, filter);
    await filter.selectOption('completed');
    const leavingAction = page.getByRole('row', { name: /leaving\.mp4/ }).getByRole('button');
    const stayingAction = page.getByRole('row', { name: /staying\.mp4/ }).getByRole('button');
    const target = focus === 'surviving' ? stayingAction : leavingAction;
    await expect(target).toBeVisible();
    await tabTo(page, target);
    if (focus === 'filter') {
      await page.keyboard.press('Shift+Tab');
      await expect(filter).toBeFocused();
    }

    items = initial.filter((row) => row !== leaving);
    await page.clock.fastForward(1500);
    await expect(leavingAction).toHaveCount(0);
    const caption = page.locator('caption').filter({ hasText: 'Processing requests of the club' });
    const empty = page.getByText('Nothing is in this stage. Choose Everything under Show to view all stages.');
    const expected = {
      removed: caption,
      surviving: stayingAction,
      filter,
      'last row': empty,
    };
    await expect(expected[focus]).toBeFocused();

    if (focus === 'last row') {
      items = [staying];
      await page.clock.fastForward(1500);
      await expect(stayingAction).toBeVisible();
      await expect(caption).toBeFocused();

      items = [];
      await page.clock.fastForward(1500);
      await expect(empty).toBeFocused();

      await tabTo(page, filter);
      items = [staying];
      await page.clock.fastForward(1500);
      await expect(stayingAction).toBeVisible();
      await expect(filter).toBeFocused();
    }
  });
}

test('an unconfirmed member action keeps keyboard continuation on its status check', async ({ page }) => {
  const member = {
    id: randomUUID(),
    email: 'focus@example.org',
    displayName: 'Focus Member',
    status: 'active',
    isAdministrator: false,
    version: 1,
  };
  await page.route('**/api/management/v1/members?**', (route) =>
    route.fulfill({ json: { items: [member], nextCursor: null } }),
  );
  await page.route(`**/api/management/v1/members/${member.id}`, (route) =>
    route.request().method() === 'PATCH'
      ? route.fulfill({ status: 502 })
      : route.fulfill({ status: 503, json: { detail: 'Unavailable. Try again.' } }),
  );
  await stubAdministrator(page);
  await page.goto('/members');
  await keyboardPress(page, page.getByRole('button', { name: 'Grant administrator access for Focus Member' }));
  const check = page.getByRole('button', { name: 'Check current member: Focus Member' });
  await expect(check).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('alert')).toContainText('Use Check current member to try again');
  await expect(check).toBeFocused();
});

for (const moveAway of [false, true]) {
  test(`a queued email retry respects keyboard focus (moved away: ${moveAway})`, async ({ page }) => {
    await stubAdministrator(page);
    const delivery = {
      id: randomUUID(),
      template: 'invitation',
      recipient: 'recipient@e2e.example.org',
      status: 'failed',
      attemptCount: 3,
      createdAt: '2026-01-01T10:00:00Z',
    };
    let queued = false;
    let sent = false;
    let respond!: () => void;
    const response = new Promise<void>((resolve) => {
      respond = resolve;
    });
    await page.route('**/api/management/v1/email-deliveries?**', (route) =>
      route.fulfill({ json: { items: queued ? [] : [delivery], nextCursor: null } }),
    );
    const retryPath = `**/api/management/v1/email-deliveries/${delivery.id}/retry?**`;
    await page.route(retryPath, async (route) => {
      await response;
      queued = true;
      await route.fulfill({ status: 202 });
    });
    await page.route(`**/api/management/v1/email-deliveries/${delivery.id}/retries/*`, (route) =>
      queued ? route.fulfill({ json: { status: sent ? 'sent' : 'queued' } }) : route.fulfill({ status: 404 }),
    );

    try {
      await page.goto('/email-deliveries');
      const filter = page.getByRole('combobox', { name: 'Show' });
      await expect(filter).toHaveValue('failed');
      const retry = page.getByRole('button', { name: `Retry email to ${delivery.recipient}` });
      await Promise.all([page.waitForRequest(retryPath), keyboardPress(page, retry)]);
      await expect(page.getByRole('button', { name: `Retrying… email to ${delivery.recipient}` })).toBeFocused();
      const elsewhere = page.getByRole('button', { name: 'Sign out' });
      if (moveAway) {
        await page.keyboard.press('Shift+Tab');
        await expect(filter).toBeFocused();
        await page.keyboard.press('Shift+Tab');
        await expect(elsewhere).toBeFocused();
      }

      respond();
      await expect(page.getByText('No email has failed. Nothing needs your attention.')).toBeVisible();
      await expect(page.getByText(`The email to ${delivery.recipient} is queued again.`)).toBeVisible();
      await expect(page.getByText(`Email to ${delivery.recipient}: Queued for delivery.`)).toBeVisible();
      await expect(moveAway ? elsewhere : filter).toBeFocused();
      sent = true;
      await expect(page.getByText(`The email to ${delivery.recipient} was sent.`)).toBeVisible();
      await expect(moveAway ? elsewhere : filter).toBeFocused();
      if (!moveAway) {
        await page.keyboard.press('ArrowDown');
        await expect(filter).toHaveValue('queued');
      }
    } finally {
      respond();
    }
  });
}

test('dismissing background results continues at the next result and then the page heading', async ({ page }) => {
  const delivery = {
    id: randomUUID(),
    template: 'invitation',
    recipient: 'dismiss@example.org',
    status: 'failed',
    attemptCount: 3,
    createdAt: '2026-01-01T10:00:00Z',
  };
  const video = {
    ...receiptVideo,
    id: randomUUID(),
    originalFileName: 'dismiss.mp4',
    teamName: 'U17',
    createdAt: delivery.createdAt,
  };
  let queued = false;
  let removed = false;
  await stubAdministrator(page);
  await stubMediaList(page, video, () => removed);
  await page.route('**/api/management/v1/email-deliveries?*', (route) =>
    route.fulfill({ json: { items: queued ? [] : [delivery], nextCursor: null } }),
  );
  await page.route(`**/api/management/v1/email-deliveries/${delivery.id}/retry?*`, (route) => {
    queued = true;
    return route.fulfill({ status: 202 });
  });
  await page.route(`**/api/management/v1/email-deliveries/${delivery.id}/retries/*`, (route) =>
    route.fulfill({ json: { status: 'sent' } }),
  );
  await page.route(`**/api/management/v1/videos/${video.id}?*`, (route) => {
    removed = true;
    return route.fulfill({
      status: 202,
      json: { status: 'completed', totalObjects: 1, remainingObjects: 0, discovering: false },
    });
  });

  await page.goto('/email-deliveries');
  await keyboardPress(page, page.getByRole('button', { name: `Retry email to ${delivery.recipient}` }));
  const background = page.getByRole('region', { name: 'Background operations' });
  await expect(background.getByText(`Email to ${delivery.recipient}: Queued for delivery.`)).toBeVisible();
  await page.clock.runFor(1000);
  const emailResult = page.getByRole('button', { name: `Dismiss result for ${delivery.recipient}` });
  await expect(emailResult).toBeVisible();

  await keyboardPress(page, page.getByRole('link', { name: 'Media' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Media' })).toBeFocused();
  await keyboardPress(page, await mediaDeleteButton(page, video));
  const dialog = page.getByRole('dialog', { name: 'Delete video' });
  await keyboardPress(page, dialog.getByRole('button', { name: 'Delete video' }));
  const videoResult = page.getByRole('button', { name: `Dismiss result for ${video.originalFileName}` });
  await expect(videoResult).toBeVisible();

  await keyboardPress(page, emailResult);
  await expect(emailResult).toHaveCount(0);
  await expect(videoResult).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(videoResult).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 1, name: 'Media' })).toBeFocused();
});

test('a pending video deletion is announced inside its confirmation dialog without submitting again', async ({
  page,
}) => {
  await stubAdministrator(page);
  let finish!: () => void;
  const response = new Promise<void>((resolve) => {
    finish = resolve;
  });
  let submissions = 0;
  let deleted = false;
  await stubMediaList(page, receiptVideo, () => deleted);
  await page.route('**/api/management/v1/media-deletions/*', (route) => route.fulfill({ status: 404 }));
  const deletion = `**/api/management/v1/videos/${receiptVideo.id}?*`;
  await page.route(deletion, async (route) => {
    expect(route.request().method()).toBe('DELETE');
    submissions++;
    await response;
    deleted = true;
    await route.fulfill({ status: 202, json: { status: 'completed', totalObjects: 1, remainingObjects: 0 } });
  });

  try {
    await page.goto('/media');
    await keyboardPress(page, await mediaDeleteButton(page, receiptVideo));
    const dialog = page.getByRole('dialog', { name: 'Delete video' });
    const announcement = dialog.locator('[aria-live="polite"][aria-atomic="true"]');
    await expect(announcement).toBeEmpty();
    await Promise.all([
      page.waitForRequest(deletion),
      keyboardPress(page, dialog.getByRole('button', { name: 'Delete video' })),
    ]);
    await expect(announcement).toHaveText('Deleting…');
    const pending = dialog.getByRole('button', { name: 'Deleting…' });
    await expect(pending).toBeFocused();
    await expect(pending).toBeDisabled();
    await page.keyboard.press('Enter');
    await page.keyboard.press('Space');
    await expect(dialog).toBeVisible();

    finish();
    await expect(dialog).toBeHidden();
    await expect(page.getByRole('status')).toHaveText(
      'Receipt.mkv was removed from coach access. Storage cleanup is queued.',
    );
    expect(submissions).toBe(1);
  } finally {
    finish();
  }
});

test('a submitted archive cannot be cancelled or submitted again while the response is pending', async ({ page }) => {
  await stubAdministrator(page);
  const first = { id: randomUUID(), name: 'First team', archived: false, version: 1 };
  const second = { id: randomUUID(), name: 'Second team', archived: false, version: 1 };
  await page.route('**/api/management/v1/teams?**', (route) =>
    route.fulfill({ json: { items: [first, second], nextCursor: null } }),
  );
  let respond!: () => void;
  const response = new Promise<void>((resolve) => {
    respond = resolve;
  });
  let finishCheck!: () => void;
  const reconciliation = new Promise<void>((resolve) => (finishCheck = resolve));
  let submissions = 0;
  let checks = 0;
  await page.route(`**/api/management/v1/teams/${first.id}`, async (route) => {
    checks++;
    await reconciliation;
    await route.fulfill({ json: { ...first, archived: true, version: 2 } });
  });
  await page.route('**/api/management/v1/teams/*/archive', async (route) => {
    submissions++;
    await response;
    await route.fulfill({ status: 409 });
  });

  try {
    await page.goto('/teams');
    await keyboardPress(page, page.getByRole('button', { name: 'Archive team First team' }));
    const dialog = page.getByRole('dialog', { name: 'Archive team' });
    await Promise.all([
      page.waitForRequest(`**/api/management/v1/teams/${first.id}/archive`),
      keyboardPress(page, dialog.getByRole('button', { name: 'Archive team' })),
    ]);
    await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeDisabled();
    await page.keyboard.press('Escape');
    const announcement = dialog.locator('[aria-live="polite"][aria-atomic="true"]');
    await expect(announcement).toHaveText('Archiving…');
    await expect(dialog.getByRole('button', { name: 'Archiving…' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(dialog).toBeVisible();

    respond();
    await expect(announcement).toHaveText('Checking team…');
    await expect(dialog.getByRole('button', { name: 'Checking team…' })).toBeFocused();
    await page.keyboard.press('Enter');
    await page.keyboard.press('Space');
    finishCheck();
    await expect(dialog).toBeHidden();
    await expect(page.getByRole('status')).toHaveText('First team is archived.');
    await page.keyboard.press('Tab');
    await expect(page.getByRole('button', { name: 'Rename Second team' })).toBeFocused();
    await keyboardPress(page, page.getByRole('button', { name: 'Archive team Second team' }));
    await expect(dialog).toContainText('Archive Second team?');
    expect(submissions).toBe(1);
    expect(checks).toBe(1);
  } finally {
    respond();
    finishCheck();
  }
});

test('keyboard paging announces each page and keeps the next row actions reachable', async ({ page }) => {
  await stubAdministrator(page);
  const pages = [
    { name: 'First team', cursor: 'next' },
    { name: 'Second team', cursor: 'last' },
    { name: 'Final team', cursor: null },
  ] as const;
  await page.route(
    (url) => url.pathname === '/api/management/v1/teams',
    async (route) => {
      const cursor = new URL(route.request().url()).searchParams.get('cursor');
      const data = pages[cursor === 'last' ? 2 : cursor === 'next' ? 1 : 0];
      await route.fulfill({
        json: { items: [{ id: data.name, name: data.name, archived: false, version: 1 }], nextCursor: data.cursor },
      });
    },
  );
  await page.goto('/teams');
  const more = page.getByRole('button', { name: 'Load more' });
  await keyboardPress(page, more);
  await expect(page.getByText('1 more item loaded. 2 shown.')).toBeVisible();
  await expect(more).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByText('1 more item loaded. 3 shown. No more items.')).toBeVisible();
  await expect(more).toHaveCount(0);
  await expect(page.getByRole('row', { name: /^Final team / })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Rename Final team' })).toBeFocused();
});

test('a keyboard user can review a stale rename and retry a coach save without leaving the dialog', async ({
  page,
}) => {
  let team = { id: randomUUID(), name: 'Original team', archived: false, version: 2 };
  let renameSaves = 0;
  let checks = 0;
  let coachSaves = 0;
  let finishRename!: () => void;
  const renameResponse = new Promise<void>((resolve) => (finishRename = resolve));
  let finishCheck!: () => void;
  const checkResponse = new Promise<void>((resolve) => (finishCheck = resolve));
  let finishCoachSave!: () => void;
  const coachResponse = new Promise<void>((resolve) => (finishCoachSave = resolve));
  await page.route('**/api/management/v1/me', (route) =>
    route.fulfill({
      json: {
        id: 'admin',
        email: administrator.email,
        displayName: 'Admin',
        isAdministrator: true,
        notificationEmailsEnabled: true,
      },
    }),
  );
  await page.route('**/api/management/v1/members?*', (route) =>
    route.fulfill({
      json: {
        items: [{ id: 'coach', displayName: coach.displayName, status: 'active', isAdministrator: false }],
        nextCursor: null,
      },
    }),
  );
  await page.route('**/api/management/v1/teams**', async (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (request.method() === 'PATCH') {
      renameSaves++;
      if (request.headers()['if-match'] === '"2"') {
        await renameResponse;
        team = { ...team, name: 'Current team', version: 3 };
        await route.fulfill({
          status: 409,
          json: {
            title: 'Conflict',
            status: 409,
            detail: 'Someone else changed this record. Reload it and try again.',
          },
        });
      } else {
        team = { ...team, name: (request.postDataJSON() as { name: string }).name, version: 4 };
        await route.fulfill({ json: team });
      }
    } else if (request.method() === 'PUT' && ++coachSaves === 1) {
      await coachResponse;
      await route.fulfill({
        status: 503,
        json: { title: 'Unavailable', status: 503, detail: 'Coaches could not be saved. Try again.' },
      });
    } else {
      if (request.method() === 'GET' && path.endsWith(`/${team.id}`) && team.version === 3) {
        checks++;
        await checkResponse;
      }
      await route.fulfill({
        json:
          request.method() === 'PUT' || path.endsWith(`/${team.id}`)
            ? team
            : { items: path.endsWith('/coaches') ? [] : [team], nextCursor: null },
      });
    }
  });

  try {
    await page.goto('/teams');
    const renameOpener = page.getByRole('button', { name: 'Rename Original team' });
    await keyboardPress(page, renameOpener);
    const rename = page.getByRole('dialog', { name: 'Rename Original team' });
    await expect(rename).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(rename).toHaveCount(0);
    await expect(renameOpener).toBeFocused();
    await page.keyboard.press('Enter');
    const name = rename.getByLabel('New team name');
    await tabTo(page, name);
    await page.keyboard.press('ControlOrMeta+a');
    await page.keyboard.type('Draft team');
    await expect(name).toHaveValue('Draft team');
    const saveName = rename.getByRole('button', { name: 'Save name' });
    await keyboardPress(page, saveName);
    const renameAnnouncements = rename.locator('[aria-live="polite"][aria-atomic="true"]');
    await expect(renameAnnouncements).toHaveText('Saving…');
    await expect(rename.getByRole('button', { name: 'Saving…' })).toBeFocused();
    await page.keyboard.press('Enter');
    finishRename();
    await expect(rename.getByRole('alert')).toContainText('Someone else changed');
    await expect(saveName).toBeFocused();
    await keyboardPress(page, rename.getByRole('button', { name: 'Check current team' }));
    await expect(renameAnnouncements.filter({ hasText: 'Checking team…' })).toHaveText('Checking team…');
    await expect(rename.getByRole('button', { name: 'Checking team…' })).toBeFocused();
    await page.keyboard.press('Space');
    finishCheck();
    await expect(rename.getByRole('status')).toContainText('Current team name: Current team');
    await expect(name).toHaveValue('Draft team');
    await keyboardPress(page, saveName);
    await expect(rename).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Rename Draft team' })).toBeFocused();

    const coachesOpener = page.getByRole('button', { name: 'Edit coaches of Draft team' });
    await keyboardPress(page, coachesOpener);
    const coaches = page.getByRole('dialog', { name: 'Coaches of Draft team' });
    const choice = coaches.getByLabel(coach.displayName);
    await tabTo(page, choice);
    await page.keyboard.press('Space');
    const saveCoaches = coaches.getByRole('button', { name: 'Save coaches' });
    await keyboardPress(page, saveCoaches);
    const coachAnnouncements = coaches.locator('[aria-live="polite"][aria-atomic="true"]');
    await expect(coachAnnouncements.filter({ hasText: 'Saving…' })).toHaveText('Saving…');
    await expect(coaches.getByRole('button', { name: 'Saving…' })).toBeFocused();
    await page.keyboard.press('Enter');
    finishCoachSave();
    await expect(coaches.getByRole('alert')).toContainText('Try again.');
    await expect(saveCoaches).toBeFocused();
    await expect(choice).toBeChecked();
    await page.keyboard.press('Enter');
    await expect(coaches).toHaveCount(0);
    await expect(coachesOpener).toBeFocused();
    expect(renameSaves).toBe(2);
    expect(checks).toBe(1);
    expect(coachSaves).toBe(2);
  } finally {
    finishRename();
    finishCheck();
    finishCoachSave();
  }
});

for (const operation of ['assignments', 'archive', 'rename', 'save coaches'] as const) {
  test(`team dialog handles denied ${operation} without offering a retry`, async ({ page }) => {
    const team = { id: randomUUID(), name: 'Denied team', archived: false, version: 2 };
    let mutations = 0;
    await page.route('**/api/management/v1/me', (route) =>
      route.fulfill({ json: { id: 'admin', email: administrator.email, displayName: 'Admin', isAdministrator: true } }),
    );
    await page.route('**/api/management/v1/members?*', (route) =>
      route.fulfill({
        json: {
          items: [{ id: 'coach', displayName: coach.displayName, status: 'active', isAdministrator: false }],
          nextCursor: null,
        },
      }),
    );
    await page.route('**/api/management/v1/teams**', async (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path.endsWith('/archive')) {
        mutations++;
        await route.abort();
      } else if (route.request().method() !== 'GET') {
        mutations++;
        await route.fulfill({ status: operation === 'rename' ? 403 : 401 });
      } else if (path.endsWith('/coaches')) {
        if (operation === 'assignments') await route.fulfill({ status: 401 });
        else
          await route.fulfill({
            json: { items: [{ memberId: 'coach', displayName: coach.displayName }], nextCursor: null },
          });
      } else if (path.endsWith(`/${team.id}`)) {
        if (operation === 'archive') await route.fulfill({ status: 403 });
        else await route.fulfill({ json: team });
      } else {
        await route.fulfill({ json: { items: [team], nextCursor: null } });
      }
    });
    await page.goto('/teams');
    const opener = page.getByRole('button', {
      name:
        operation === 'archive'
          ? 'Archive team Denied team'
          : operation === 'rename'
            ? 'Rename Denied team'
            : 'Edit coaches of Denied team',
    });
    await keyboardPress(page, opener);
    const dialog = page.getByRole('dialog');
    if (operation === 'archive') await keyboardPress(page, dialog.getByRole('button', { name: 'Archive team' }));
    if (operation === 'rename') {
      await dialog.getByLabel('New team name').fill('Private draft');
      await keyboardPress(page, dialog.getByRole('button', { name: 'Save name' }));
    }
    if (operation === 'save coaches') {
      await expect(dialog.getByRole('checkbox', { name: coach.displayName })).toBeChecked();
      await keyboardPress(page, dialog.getByRole('button', { name: 'Save coaches' }));
    }
    const notice = dialog.getByRole('alert');
    await expect(notice).toContainText(
      operation === 'archive' || operation === 'rename' ? 'Ask one of the club’s administrators' : 'Sign in again',
    );
    await expect(
      dialog.getByRole('button', { name: /retry assignments|check current team|save|archive team/i }),
    ).toHaveCount(0);
    await expect(dialog).toHaveAccessibleName(
      operation === 'archive' ? 'Archive team' : operation === 'rename' ? 'Rename team' : 'Edit coaches',
    );
    await expect(dialog).not.toContainText('Denied team');
    await expect(dialog).not.toContainText('Nothing is deleted');
    await expect(dialog).not.toContainText(coach.displayName);
    await expect(dialog.getByRole('textbox')).toHaveCount(0);
    await expect(dialog.getByRole('checkbox')).toHaveCount(0);
    await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(dialog).toHaveCount(0);
    await expect(opener).toBeFocused();
    expect(mutations).toBe(operation === 'assignments' ? 0 : 1);
  });
}

for (const picker of [false, true]) {
  for (const result of ['loaded', 'empty', 'failed'] as const) {
    for (const moveAway of [false, true]) {
      test(`first-page ${picker ? 'coach picker' : 'table'} retry: ${result} (moved away: ${moveAway})`, async ({
        page,
      }) => {
        const team = { id: 'retry-team', name: 'Retry team', archived: false, version: 1 };
        const member = { id: 'retry-coach', displayName: 'Assigned coach', status: 'active', isAdministrator: false };
        const teamsPath = '**/api/management/v1/teams?*';
        const retryPath = picker ? '**/api/management/v1/members?*' : teamsPath;
        let finish!: () => void;
        const pending = new Promise<void>((resolve) => (finish = resolve));
        let attempts = 0;

        await page.route('**/api/management/v1/me', (route) =>
          route.fulfill({ json: { ...member, isAdministrator: true } }),
        );
        if (picker) {
          await page.route(teamsPath, (route) => route.fulfill({ json: { items: [team], nextCursor: null } }));
          await page.route(`**/api/management/v1/teams/${team.id}`, (route) => route.fulfill({ json: team }));
          await page.route(`**/api/management/v1/teams/${team.id}/coaches?*`, (route) =>
            route.fulfill({ json: { items: [{ memberId: member.id }], nextCursor: null } }),
          );
        }
        await page.route(retryPath, async (route) => {
          const attempt = ++attempts;
          if (attempt > 1) await pending;
          if (attempt === 1 || result === 'failed') {
            await route.fulfill({
              status: 503,
              contentType: 'application/problem+json',
              json: {
                type: 'https://herberger.app/problems/dependency-unavailable',
                title: 'A required service is unavailable.',
                status: 503,
                detail: 'The list is unavailable. Try again.',
              },
            });
          } else {
            await route.fulfill({
              json: { items: result === 'empty' ? [] : [picker ? member : team], nextCursor: null },
            });
          }
        });

        try {
          await page.goto('/teams');
          const editor = page.getByRole('dialog', { name: 'Coaches of Retry team' });
          if (picker) await keyboardPress(page, page.getByRole('button', { name: 'Edit coaches of Retry team' }));
          const surface = picker ? editor : page.getByRole('main');
          const retry = surface.getByRole('button', { name: picker ? 'Retry members' : 'Try again' });
          const alertText = picker ? /Eligible members could not be loaded/ : /The list is unavailable/;
          const alert = surface.getByRole('alert').filter({ hasText: alertText });
          const status = surface.locator('.list-status');
          await expect(alert).toBeVisible();
          await keyboardPress(page, retry);
          const busy = surface.getByRole('button', { name: 'Retrying…' });
          await expect(busy).toBeFocused();
          await expect(busy).toHaveAttribute('aria-disabled', 'true');
          await expect(status).toHaveText(picker ? 'Loading eligible members…' : 'Loading…');
          await expect(status).toHaveAttribute('aria-live', 'polite');
          await expect(alert).toHaveCount(0);
          await page.keyboard.press('Enter');
          const elsewhere = surface.getByRole('button', { name: picker ? 'Cancel' : 'Create team' });
          if (moveAway) await tabTo(page, elsewhere);

          finish();
          let target = retry;
          if (result === 'failed') {
            await expect(alert).toBeVisible();
            await expect(retry).toHaveAttribute('aria-disabled', 'false');
          } else if (result === 'empty') {
            await expect(status).toHaveText(picker ? 'No eligible members found.' : 'The retry found no items.');
            target = surface.getByText(picker ? /^There are no members to choose from/ : /^There are no teams yet/);
          } else {
            await expect(status).toHaveText(picker ? 'Eligible members loaded.' : 'List loaded.');
            target = picker
              ? editor.getByRole('checkbox', { name: member.displayName })
              : surface.locator('caption').filter({ hasText: 'Teams of the club' });
            if (picker) await expect(target).toBeChecked();
          }
          await expect(moveAway ? elsewhere : target).toBeFocused();
          expect(attempts).toBe(2);
        } finally {
          finish();
        }
      });
    }
  }
}

for (const failFirst of [false, true]) {
  test(`coach assignment loading keeps keyboard focus in the editor (initial failure: ${failFirst})`, async ({
    page,
  }) => {
    await stubAdministrator(page);
    const team = { id: randomUUID(), name: 'Assignment focus team', archived: false, version: 2 };
    const assignmentsPath = `**/api/management/v1/teams/${team.id}/coaches?**`;
    let finishInitial!: () => void;
    let finishRetry!: () => void;
    const initial = new Promise<void>((resolve) => (finishInitial = resolve));
    const retry = new Promise<void>((resolve) => (finishRetry = resolve));
    let attempts = 0;
    await page.route('**/api/management/v1/teams?**', (route) =>
      route.fulfill({ json: { items: [team], nextCursor: null } }),
    );
    await page.route(`**/api/management/v1/teams/${team.id}`, (route) => route.fulfill({ json: team }));
    await page.route('**/api/management/v1/members?*', (route) =>
      route.fulfill({
        json: {
          items: [{ id: 'fixture-coach', displayName: coach.displayName, status: 'active', isAdministrator: false }],
          nextCursor: null,
        },
      }),
    );
    await page.route(assignmentsPath, async (route) => {
      const first = ++attempts === 1;
      await (first ? initial : retry);
      if (first && failFirst) {
        await route.fulfill({ status: 503, json: { status: 503, detail: 'Assignments are unavailable.' } });
      } else {
        await route.fulfill({ json: { items: [], nextCursor: null } });
      }
    });
    try {
      await page.goto('/teams');
      const opener = page.getByRole('button', { name: `Edit coaches of ${team.name}` });
      await Promise.all([page.waitForRequest(assignmentsPath), keyboardPress(page, opener)]);
      const editor = page.getByRole('dialog', { name: `Coaches of ${team.name}` });
      const cancel = editor.getByRole('button', { name: 'Cancel' });
      await expect(editor.getByRole('status')).toHaveText('Loading assigned coaches…');
      await expect(cancel).toBeFocused();
      finishInitial();

      if (failFirst) {
        await expect(editor.getByRole('alert')).toContainText('The assigned coaches could not be loaded');
        await expect(cancel).toBeFocused();
        const retryButton = editor.getByRole('button', { name: 'Retry assignments' });
        await page.keyboard.press('Shift+Tab');
        await expect(retryButton).toBeFocused();
        await Promise.all([page.waitForRequest(assignmentsPath), page.keyboard.press('Enter')]);
        await expect(editor.getByRole('status')).toHaveText('Loading assigned coaches…');
        await expect(cancel).toBeFocused();
        finishRetry();
      }

      await expect(editor.getByLabel(coach.displayName)).toBeVisible();
      await expect(cancel).toBeFocused();
      await page.keyboard.press('Tab');
      await expect(editor.getByRole('button', { name: 'Save coaches' })).toBeFocused();
      await page.keyboard.press('Escape');
      await expect(opener).toBeFocused();
    } finally {
      finishInitial();
      finishRetry();
    }
  });
}

for (const moveAway of [false, true]) {
  test(`checking an active Staff Manager in the list respects keyboard focus (moved away: ${moveAway})`, async ({
    page,
  }) => {
    const collection = '**/api/management/v1/staff-managers';
    const manager = {
      id: 'active-runner',
      displayName: 'Active runner',
      contactEmail: 'active@e2e.example.org',
      status: 'active',
      registeredAt: receiptCreatedAt,
    };
    const detail = `${collection}/${manager.id}`;
    const response = deferred();
    let revocations = 0;
    let checks = 0;
    await page.route('**/api/management/v1/me', (route) =>
      route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
    );
    await page.route(`${collection}?*`, (route) => route.fulfill({ json: { items: [manager] } }));
    await page.route(`${detail}/revoke`, (route) => {
      revocations++;
      return route.fulfill({ status: 502 });
    });
    await page.route(detail, async (route) => {
      if (++checks <= 2) return route.fulfill({ status: 503 });
      await response.promise;
      return route.fulfill({ json: manager });
    });

    await page.goto('/staff-managers');
    const revoke = page.getByRole('button', { name: `Revoke ${manager.displayName}` });
    await expect(revoke).toBeVisible();
    await keyboardPress(page, revoke);
    const dialog = page.getByRole('dialog', { name: 'Revoke Staff Manager' });
    await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
    const confirm = dialog.getByRole('button', { name: 'Revoke Staff Manager', exact: true });
    await expect(confirm).toBeVisible();
    await expect(confirm).toHaveText('Revoke Staff Manager');
    await keyboardPress(page, confirm);
    await expect(dialog).toBeHidden();

    const check = page.getByRole('button', { name: `Check registration: ${manager.displayName}` });
    await Promise.all([page.waitForResponse(detail), keyboardPress(page, check)]);
    await expect(check).toBeEnabled();
    await expect(check).toBeFocused();
    await expect(page.getByRole('alert').filter({ hasText: 'Use Check registration to try again' })).toBeVisible();

    const showJobs = page.getByRole('button', { name: `Show jobs of ${manager.displayName}` });
    try {
      await page.keyboard.press('Enter');
      await expect(page.getByRole('button', { name: `Checking registration…: ${manager.displayName}` })).toBeFocused();
      if (moveAway) await tabTo(page, showJobs);
    } finally {
      response.resolve();
    }
    await expect(page.getByRole('alert').filter({ hasText: 'is still active' })).toContainText(
      'The current registration does not confirm revocation. Review it before trying again.',
    );
    await expect(check).toHaveCount(0);
    await expect(moveAway ? showJobs : page.getByRole('heading', { name: 'All registrations' })).toBeFocused();
    if (!moveAway) await tabTo(page, showJobs);
    await page.keyboard.press('Tab');
    await expect(revoke).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    expect(revocations).toBe(1);
    expect(checks).toBe(3);
  });
}

for (const moveAway of [false, true]) {
  test(`checking a recovered Staff Manager registration respects keyboard focus (moved away: ${moveAway})`, async ({
    page,
  }) => {
    const collection = '**/api/management/v1/staff-managers';
    const manager = {
      displayName: 'Recovered runner',
      contactEmail: 'recovered@e2e.example.org',
      status: 'active',
      registeredAt: '2026-01-01T10:00:00Z',
    };
    let registrationId: string;
    let checks = 0;
    let revocations = 0;
    let releaseUnavailable!: () => void;
    let releaseConfirmed!: () => void;
    const unavailable = new Promise<void>((resolve) => {
      releaseUnavailable = resolve;
    });
    const confirmed = new Promise<void>((resolve) => {
      releaseConfirmed = resolve;
    });
    await page.route('**/api/management/v1/me', (route) =>
      route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
    );
    await page.route(`${collection}?*`, (route) => route.fulfill({ json: { items: [] } }));
    await page.route(collection, (route) => {
      expect(route.request().method()).toBe('POST');
      registrationId = route.request().postDataJSON().registrationId;
      return route.fulfill({ status: 502 });
    });
    await page.route(`${collection}/*/revoke`, (route) => {
      expect(route.request().method()).toBe('POST');
      expect(new URL(route.request().url()).pathname).toBe(
        `/api/management/v1/staff-managers/${registrationId}/revoke`,
      );
      revocations++;
      return route.fulfill({ status: 502 });
    });
    await page.route(`${collection}/*`, async (route) => {
      expect(new URL(route.request().url()).pathname).toBe(`/api/management/v1/staff-managers/${registrationId}`);
      const record = { ...manager, id: registrationId };
      switch (++checks) {
        case 1:
          return route.fulfill({ json: record });
        case 2:
          return route.fulfill({ status: 503 });
        case 3:
          await unavailable;
          return route.fulfill({ status: 503 });
        case 4:
          await confirmed;
          return route.fulfill({
            json: { ...record, status: 'revoked', revokedAt: record.registeredAt, settlementStatus: 'completed' },
          });
        default:
          throw new Error('Unexpected registration check.');
      }
    });

    await page.goto('/staff-managers');
    const name = page.getByLabel('Name', { exact: true });
    await keyboardFill(page, name, manager.displayName);
    await keyboardFill(page, page.getByLabel('Contact email'), manager.contactEmail);
    await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
    await keyboardPress(page, page.getByRole('button', { name: 'Revoke recovered registration' }));
    const dialog = page.getByRole('dialog', { name: 'Revoke Staff Manager' });
    await keyboardPress(page, dialog.getByRole('button', { name: 'Revoke Staff Manager', exact: true }));
    await expect(dialog).toBeHidden();

    const check = page.getByRole('button', { name: 'Check recovered registration' });
    const pending = page.getByRole('button', { name: 'Checking registration…', exact: true });
    const pendingAnnouncement = page
      .locator('[aria-live="polite"]')
      .filter({ hasText: 'Checking recovered registration…' });
    await keyboardPress(page, check);
    try {
      await expect(pending).toBeFocused();
      await expect(pendingAnnouncement).toHaveCount(1);
      await page.keyboard.press('Enter');
    } finally {
      releaseUnavailable();
    }
    await expect(check).toBeFocused();
    await expect(check).toBeEnabled();
    expect(checks).toBe(3);

    await page.keyboard.press('Enter');
    try {
      await expect(pending).toBeFocused();
      await expect(pendingAnnouncement).toHaveCount(1);
      if (moveAway) await tabTo(page, name);
    } finally {
      releaseConfirmed();
    }
    await expect(page.getByRole('status').filter({ hasText: 'Recovered runner lost access' })).toBeVisible();
    await expect(pendingAnnouncement).toHaveCount(0);
    await expect(check).toHaveCount(0);
    await expect(moveAway ? name : page.getByRole('heading', { name: 'All registrations' })).toBeFocused();
    expect(revocations).toBe(1);
    expect(checks).toBe(4);
  });
}

test('closing Staff Manager dialogs returns keyboard focus to the action that opened them', async ({ page }) => {
  const name = `Runner ${randomUUID()}`;
  const email = 'runner@e2e.example.org';
  await signIn(page, administrator.email, administrator.password, { sessionStatus: 200, heading: 'Members' });
  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Staff Managers' })).toBeFocused();
  const nameField = page.getByLabel('Name', { exact: true });
  const emailField = page.getByLabel('Contact email');
  await keyboardFill(page, nameField, name);
  await keyboardFill(page, emailField, email);

  const register = page.getByRole('button', { name: 'Register Staff Manager' });
  await tabTo(page, register);
  await expect(nameField).toHaveValue(name);
  await expect(emailField).toHaveValue(email);
  await expect(register).toBeFocused();
  const [registration] = await Promise.all([
    page.waitForRequest(
      (request) =>
        new URL(request.url()).pathname === '/api/management/v1/staff-managers' && request.method() === 'POST',
    ),
    page.keyboard.press('Enter'),
  ]);
  expect(registration.postDataJSON()).toMatchObject({ displayName: name, contactEmail: email });
  const secret = page.getByRole('dialog', { name: `Secret for ${name}` });
  await keyboardPress(page, secret.getByRole('button', { name: 'I have stored the secret' }));
  await expect(secret).toHaveCount(0);
  await expect(register).toBeFocused();

  const showJobs = page.getByRole('button', { name: `Show jobs of ${name}` });
  await keyboardPress(page, showJobs);
  const jobs = page.getByRole('dialog', { name: `Jobs of ${name}` });
  await expect(jobs.getByRole('button', { name: 'Close' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(jobs).toHaveCount(0);
  await expect(showJobs).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(jobs).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(jobs).toHaveCount(0);
  await expect(showJobs).toBeFocused();
});

test.describe('retry feedback on live lists', () => {
  const collection = '**/api/management/v1/staff-managers';
  const manager = {
    id: 'live-runner',
    displayName: 'Live runner',
    contactEmail: 'runner@e2e.example.org',
    status: 'active',
    registeredAt: receiptCreatedAt,
  };
  const attempt = {
    id: 'first-attempt',
    jobId: 'first-job',
    jobKind: 'detection',
    attemptNumber: 1,
    claimedAt: receiptCreatedAt,
    progressPercent: 40,
  };
  for (const entry of ['Processing entry', 'Processing stage change', 'Staff Manager job history'] as const) {
    for (const retryFails of [false, true]) {
      test(`${entry} recovers by polling after a failed first-page ${retryFails ? 'retry' : 'load'}`, async ({
        page,
      }) => {
        const jobs = entry === 'Staff Manager job history';
        const filtered = entry === 'Processing stage change';
        const endpoint = jobs ? `${collection}/${manager.id}/attempts?*` : '**/api/management/v1/analyses?*';
        const latest = {
          ...receiptAnalysis,
          id: 'new-rendering',
          videoFileName: 'Newly rendering.mkv',
          stage: 'rendering',
        };
        const reads: { stage: string | null; cursor: string | null }[] = [];
        const initialError = 'This list is temporarily unavailable. Try again.';
        const retryError = 'This list is still unavailable. Try again.';
        let available = false;
        await page.route('**/api/management/v1/me', (route) =>
          route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
        );
        await page.route(`${collection}?*`, (route) => route.fulfill({ json: { items: [manager], nextCursor: null } }));
        await page.route(endpoint, (route) => {
          const { searchParams } = new URL(route.request().url());
          const stage = searchParams.get('stage');
          reads.push({ stage, cursor: searchParams.get('cursor') });
          if (filtered && reads.length === 1) {
            return route.fulfill({ json: { items: [receiptAnalysis], nextCursor: null } });
          }
          if (!available) {
            return route.fulfill({
              status: 503,
              json: { title: reads.length === (filtered ? 2 : 1) ? initialError : retryError },
            });
          }
          return route.fulfill({ json: { items: retryFails ? [] : [jobs ? attempt : latest], nextCursor: null } });
        });
        const now = new Date('2026-01-01T00:00:00Z');
        await page.clock.install({ time: now });
        await page.clock.pauseAt(new Date(now.getTime() + 1000));

        await page.goto(jobs ? '/staff-managers' : '/analyses');
        if (jobs) await keyboardPress(page, page.getByRole('button', { name: `Show jobs of ${manager.displayName}` }));
        const list = page.getByRole('region', {
          name: jobs ? `Jobs claimed by ${manager.displayName}` : 'Processing requests of the club',
        });
        const filter = page.getByRole('combobox', { name: 'Show' });
        const oldRow = list.getByRole('cell', { name: receiptAnalysis.videoFileName, exact: true });
        if (filtered) {
          await expect(oldRow).toBeVisible();
          await tabTo(page, filter);
          await page.keyboard.press('r');
          await expect(filter).toHaveValue('rendering');
        }

        const alert = list.getByRole('alert');
        const retry = list.getByRole('button', { name: 'Try again' });
        await expect(alert).toHaveText(initialError);
        await tabTo(page, retry);
        if (retryFails) {
          await page.keyboard.press('Enter');
          await expect(alert).toHaveText(retryError);
        }
        await expect(retry).toBeEnabled();
        await expect(retry).toBeFocused();
        const status = list.locator('.list-status[aria-live="polite"]');
        await expect(status).toBeEmpty();

        await page.clock.runFor(1500);
        await expect(
          list.getByText('Could not refresh this list. It will be checked again automatically.'),
        ).toBeVisible();
        await expect(alert).toHaveText(retryFails ? retryError : initialError);
        await expect(retry).toBeEnabled();
        await expect(retry).toBeFocused();

        available = true;
        await page.clock.runFor(1500);
        const recovery = retryFails
          ? list.getByText(
              jobs
                ? "This Staff Manager hasn't claimed any jobs yet. Jobs appear here after it claims work."
                : filtered
                  ? 'Nothing is in this stage. Choose Everything under Show to view all stages.'
                  : 'Nothing has been processed yet. Coaches request processing in the Client.',
              { exact: true },
            )
          : list.locator('caption');
        if (!retryFails) {
          await expect(
            list.getByRole('cell', { name: jobs ? '40 %' : latest.videoFileName, exact: true }),
          ).toBeVisible();
        }
        await expect(recovery).toBeVisible();
        await expect(recovery).toBeFocused();
        await expect(alert).toHaveCount(0);
        await expect(retry).toHaveCount(0);
        await expect(oldRow).toHaveCount(0);
        await expect(status).toBeEmpty();
        expect(reads).toEqual([
          ...(filtered ? [{ stage: null, cursor: null }] : []),
          ...Array.from({ length: retryFails ? 4 : 3 }, () => ({ stage: filtered ? 'rendering' : null, cursor: null })),
        ]);
      });
    }
  }

  for (const scenario of [
    {
      name: 'Processing',
      path: '/analyses',
      endpoint: '**/api/management/v1/analyses?*',
      caption: 'Processing requests of the club',
      emptyText: 'Nothing has been processed yet. Coaches request processing in the Client.',
      first: { row: receiptAnalysis, cell: receiptAnalysis.videoFileName },
      next: { row: { ...receiptAnalysis, id: 'next-analysis', videoFileName: 'Next.mkv' }, cell: 'Next.mkv' },
      updated: { row: { ...receiptAnalysis, matchTitle: 'Updated fixture' }, cell: 'Updated fixture' },
    },
    {
      name: 'Staff Manager job history',
      path: '/staff-managers',
      endpoint: `${collection}/${manager.id}/attempts?*`,
      caption: `Jobs claimed by ${manager.displayName}`,
      emptyText: "This Staff Manager hasn't claimed any jobs yet. Jobs appear here after it claims work.",
      first: { row: attempt, cell: '40 %' },
      next: { row: { ...attempt, id: 'next-attempt', jobId: 'next-job', progressPercent: 25 }, cell: '25 %' },
      updated: { row: { ...attempt, progressPercent: 80 }, cell: '80 %' },
    },
  ]) {
    for (const moveAway of [false, true]) {
      test(`${scenario.name} keeps explicit retry feedback when polling (moved away: ${moveAway})`, async ({
        page,
      }) => {
        const error = 'The list could not be loaded. Try again.';
        let firstRead = true;
        let items: (typeof scenario.first.row)[] = [];
        let nextCursor: string | null = null;
        await page.route('**/api/management/v1/me', (route) =>
          route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
        );
        await page.route(`${collection}?*`, (route) => route.fulfill({ json: { items: [manager], nextCursor: null } }));
        await page.route(scenario.endpoint, (route) => {
          if (firstRead) {
            firstRead = false;
            return route.fulfill({ status: 503, json: { title: error } });
          }
          return route.fulfill({
            json: new URL(route.request().url()).searchParams.has('cursor')
              ? { items: [scenario.next.row], nextCursor: null }
              : { items, nextCursor },
          });
        });
        const now = new Date('2026-01-01T00:00:00Z');
        await page.clock.install({ time: now });
        await page.clock.pauseAt(new Date(now.getTime() + 1000));

        await page.goto(scenario.path);
        let elsewhere = page.getByRole('combobox', { name: 'Show' });
        if (scenario.path === '/staff-managers') {
          await keyboardPress(page, page.getByRole('button', { name: `Show jobs of ${manager.displayName}` }));
          elsewhere = page.getByRole('dialog').getByRole('button', { name: 'Close' });
        }
        const list = page.getByRole('region', { name: scenario.caption });
        const status = list.locator('.list-status[aria-live="polite"]');
        const empty = list.getByText(scenario.emptyText, { exact: true });
        const retryResult = 'The retry found no items.';
        await expect(list.getByRole('alert')).toHaveText(error);
        await keyboardPress(page, list.getByRole('button', { name: 'Try again' }));
        await expect(empty).toBeFocused();
        await expect(status).toHaveText(retryResult);
        if (moveAway) await tabTo(page, elsewhere);

        const announcement = await status.evaluateHandle((element) => {
          const changes: MutationRecord[] = [];
          const observer = new MutationObserver((records) => changes.push(...records));
          observer.observe(element, { childList: true, characterData: true, subtree: true });
          return { element, changes, observer };
        });
        items = [scenario.first.row];
        nextCursor = 'next';
        await page.clock.runFor(1500);
        await expect(list.getByRole('cell', { name: scenario.first.cell, exact: true })).toBeVisible();
        await expect(empty).toHaveCount(0);
        await expect(moveAway ? elsewhere : list.locator('caption')).toBeFocused();
        await expect(status).toHaveText(retryResult);
        expect(
          await announcement.evaluate(({ element, changes, observer }) => {
            observer.disconnect();
            return { connected: element.isConnected, mutations: changes.length };
          }),
        ).toEqual({ connected: true, mutations: 0 });

        await keyboardPress(page, list.getByRole('button', { name: 'Load more' }));
        const nextCell = list.getByRole('cell', { name: scenario.next.cell, exact: true });
        await expect(nextCell).toBeVisible();
        await expect(status).toHaveText('1 more item loaded. 2 shown. No more items.');

        items = [scenario.updated.row, scenario.next.row];
        nextCursor = null;
        await page.clock.runFor(1500);
        await expect(list.getByRole('cell', { name: scenario.updated.cell, exact: true })).toBeVisible();
        await expect(nextCell).toBeVisible();
        await expect(status).toBeEmpty();
      });
    }
  }
});

for (const outcome of ['loaded', 'moved away', 'missing', 'timed out', 'signed out', 'forbidden'] as const) {
  test(`analysis details retry preserves keyboard continuation: ${outcome}`, async ({ page }) => {
    const analysis: ManagedAnalysis = {
      id: 'retry-analysis',
      videoId: 'video',
      videoFileName: 'Retry analysis.mkv',
      matchId: 'match',
      matchTitle: 'Retry match',
      teamName: 'Retry team',
      requestedByName: 'Coach',
      stage: 'completed',
      stageChangedAt: '2026-01-01T00:00:00Z',
      createdAt: '2026-01-01T00:00:00Z',
      artifacts: [],
    };
    let attempts = 0;
    let finish!: () => void;
    const stalled = new Promise<void>((resolve) => (finish = resolve));
    await page.route('**/api/management/v1/me', (route) =>
      route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
    );
    await page.route(`**/api/management/v1/analyses/${analysis.id}`, async (route) => {
      if (++attempts === 1) return route.fulfill({ status: 503 });
      await stalled;
      if (outcome === 'timed out') return route.abort();
      if (outcome === 'signed out') return route.fulfill({ status: 401 });
      if (outcome === 'forbidden') return route.fulfill({ status: 403 });
      return outcome === 'missing' ? route.fulfill({ status: 404 }) : route.fulfill({ json: analysis });
    });

    try {
      await page.goto(`/analyses/${analysis.id}`);
      const main = page.getByRole('main');
      const status = main.getByRole('status');
      const alert = main.getByRole('alert');
      const retry = main.getByRole('button', { name: 'Try again' });
      const back = main.getByRole('link', { name: 'Back to Processing' });
      const error = 'The analysis could not be loaded. Check your connection and try again.';
      await expect(alert).toHaveText(error);
      await keyboardPress(page, retry);

      const busy = main.getByRole('button', { name: 'Retrying…' });
      await expect(busy).toBeFocused();
      await expect(busy).toHaveAttribute('aria-disabled', 'true');
      await expect(status).toHaveText('Loading the analysis…');
      await expect(alert).toHaveCount(0);
      await page.keyboard.press('Enter');
      await page.keyboard.press('Space');
      if (outcome === 'moved away') await tabTo(page, back);
      if (outcome !== 'timed out') finish();

      if (outcome === 'timed out') {
        await expect(alert).toHaveText(error, { timeout: 8000 });
        await expect(retry).toBeEnabled();
        await expect(retry).toBeFocused();
      } else if (outcome === 'missing') {
        await expect(alert).toHaveText(/This analysis is no longer available/);
        await expect(main.getByRole('heading', { name: 'Analysis details' })).toBeFocused();
        await page.keyboard.press('Tab');
        await expect(back).toBeFocused();
      } else if (outcome === 'signed out' || outcome === 'forbidden') {
        await expect(alert).toHaveText(
          outcome === 'signed out'
            ? /Sign in again to view this analysis/
            : /Ask one of the club’s administrators if you need access/,
        );
        await expect(retry).toHaveCount(0);
        await expect(main.getByRole('heading', { name: 'Analysis details' })).toBeFocused();
      } else {
        await expect(status).toHaveText('Analysis loaded.');
        await expect(
          outcome === 'moved away' ? back : main.getByRole('heading', { name: analysis.videoFileName }),
        ).toBeFocused();
      }
      expect(attempts).toBe(2);
    } finally {
      finish();
    }
  });
}

for (const [status, moveAway, guidance] of [
  [403, false, /Ask one of the club’s administrators/],
  [404, false, /This analysis is no longer available/],
  [404, true, /This analysis is no longer available/],
  [503, false, /The analysis could not be refreshed/],
] as const) {
  test(`live analysis refresh ${status} preserves keyboard continuation${moveAway ? ' after moving focus' : ''}`, async ({
    page,
  }) => {
    const analysis: ManagedAnalysis = {
      id: 'refresh-focus-analysis',
      videoId: 'video',
      videoFileName: 'Live focus.mkv',
      matchId: 'match',
      matchTitle: 'Friendly',
      teamName: 'U15',
      requestedByName: 'Coach',
      stage: 'waiting',
      stageChangedAt: '2026-01-01T00:00:00Z',
      createdAt: '2026-01-01T00:00:00Z',
      artifacts: [],
    };
    let attempts = 0;
    let finish!: () => void;
    const stalled = new Promise<void>((resolve) => (finish = resolve));
    await page.route('**/api/management/v1/me', (route) =>
      route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
    );
    await page.route(`**/api/management/v1/analyses/${analysis.id}`, async (route) => {
      switch (++attempts) {
        case 1:
          return route.fulfill({ status: 503 });
        case 2:
          return route.fulfill({ json: analysis });
        default:
          await stalled;
          return route.fulfill({ status });
      }
    });
    try {
      await page.goto(`/analyses/${analysis.id}`);
      const main = page.getByRole('main');
      const summary = main.getByRole('heading', { name: analysis.videoFileName });
      const back = main.getByRole('link', { name: 'Back to Processing' });
      await keyboardPress(page, main.getByRole('button', { name: 'Try again' }));
      await expect(summary).toBeFocused();
      if (moveAway) {
        await page.keyboard.press('Shift+Tab');
        await expect(back).toBeFocused();
      }
      finish();

      await expect(main.getByRole('alert')).toHaveText(guidance);
      if (status === 503) {
        await expect(summary).toBeFocused();
      } else {
        await expect(summary).toHaveCount(0);
        await expect(moveAway ? back : main.getByRole('heading', { name: 'Analysis details' })).toBeFocused();
        if (!moveAway) {
          await page.keyboard.press('Tab');
          await expect(back).toBeFocused();
        }
      }
    } finally {
      finish();
    }
  });
}

test('open analysis details recover from a refresh failure and show final results without reloading', async ({
  page,
}) => {
  const analysis: ManagedAnalysis = {
    id: 'live-analysis',
    videoId: 'video',
    videoFileName: 'Live analysis.mkv',
    matchId: 'match',
    matchTitle: 'Friendly',
    teamName: 'U15',
    requestedByName: 'Coach',
    stage: 'waiting',
    stageChangedAt: '2026-01-01T00:00:00Z',
    createdAt: '2026-01-01T00:00:00Z',
    artifacts: [],
  };
  let reads = 0;
  await page.route('**/api/management/v1/me', (route) =>
    route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
  );
  await page.route(`**/api/management/v1/analyses/${analysis.id}`, (route) => {
    switch (++reads) {
      case 1:
        return route.fulfill({ json: analysis });
      case 2:
        return route.fulfill({ json: { ...analysis, stage: 'detecting', stageChangedAt: '2026-01-01T00:01:00Z' } });
      case 3:
        return route.fulfill({ status: 503 });
      default:
        return route.fulfill({
          json: {
            ...analysis,
            stage: 'completed',
            stageChangedAt: '2026-01-01T00:02:00Z',
            artifacts: [
              { id: 'overlay', kind: 'overlay-video', sizeBytes: 100, createdAt: analysis.createdAt, version: 1 },
            ],
          },
        });
    }
  });
  const now = new Date('2026-01-01T00:00:00Z');
  await page.clock.install({ time: now });
  await page.clock.pauseAt(new Date(now.getTime() + 1000));
  await page.goto(`/analyses/${analysis.id}`);

  const main = page.getByRole('main');
  const back = main.getByRole('link', { name: 'Back to Processing' });
  await expect(main.getByText('Waiting for a Staff Manager', { exact: true })).toBeVisible();
  await tabTo(page, back);
  await page.clock.runFor(1500);
  await expect(main.getByText('Detecting', { exact: true })).toBeVisible();
  await page.clock.runFor(1500);
  await expect(main.getByRole('alert')).toHaveText(
    'The analysis could not be refreshed. Check your connection and try again.',
  );
  await expect(main.getByText('Detecting', { exact: true })).toBeVisible();
  await expect(back).toBeFocused();

  await keyboardPress(page, main.getByRole('button', { name: 'Try again' }));
  await expect(main.getByRole('status')).toHaveText('Analysis updated.');
  await expect(main.getByText('Completed', { exact: true })).toBeVisible();
  await expect(main.getByRole('listitem')).toHaveText('Overlay video (100 bytes)');
  await expect(main.getByRole('heading', { name: analysis.videoFileName })).toBeFocused();
  await expect(main.getByRole('alert')).toHaveCount(0);
  await page.clock.runFor(6000);
  expect(reads).toBe(4);
});

test('the job failure email opens the named analysis after administrator sign-in only', async ({ browser, page }) => {
  const link = process.env[failedAnalysisLinkVariable];
  if (!link) throw new Error(`Provide the rendered job failure email link via ${failedAnalysisLinkVariable}.`);
  const { origin, pathname, search, hash } = new URL(link);
  expect(origin).toBe(new URL(baseURL).origin);
  expect(pathname).toMatch(/^\/analyses\/[^/]+$/);
  expect(search + hash).toBe('');
  const filename = 'failed-analysis.mkv';
  await page.goto(link);
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();
  await submitSignIn(page, administrator.email, administrator.password);
  await expect(page).toHaveURL(link);
  await expect(page.getByRole('heading', { name: filename })).toBeVisible();
  await expect(page.getByText('The detection job failed.', { exact: true })).toBeVisible();
  await expectAccessible(page);

  await page.goto(`/analyses/${randomUUID()}`);
  await expect(page.getByText(/This analysis is no longer available/)).toBeVisible();
  await page.getByRole('link', { name: 'Back to Processing' }).click();
  await expect(page.getByRole('heading', { name: 'Processing status' })).toBeVisible();

  const other = await browser.newContext({ ignoreHTTPSErrors: true });
  try {
    const coachPage = await other.newPage();
    await coachPage.goto(link);
    await expect(coachPage.getByRole('heading', { name: 'Sign in' })).toBeVisible();
    await submitSignIn(coachPage, coach.email, coach.password);
    await expect(coachPage).toHaveURL(link);
    await expect(coachPage.getByRole('heading', { name: 'No permission' })).toBeVisible();
    await expect(coachPage.getByText(filename)).toHaveCount(0);
    const denied = await coachPage.request.get(new URL(`/api/management/v1${pathname}`, link).href);
    expect(denied.status()).toBe(403);
    expect(await denied.text()).not.toContain(filename);
  } finally {
    await other.close();
  }
});

test('static administration pages and the revoke dialog have no WCAG 2.2 AA violations', async ({ page }) => {
  for (const path of ['/sign-in', '/recovery', '/recovery/unknown-token', '/invitations/unknown-token']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expectAccessible(page);
  }

  await signIn(page, administrator.email, administrator.password, { sessionStatus: 200, heading: 'Members' });
  await page.goto('/settings');
  await expect(page.getByRole('heading', { level: 1, name: 'Settings' })).toBeVisible();
  await expect(page).toHaveTitle('Settings – Herberger club administration');
  await expectAccessible(page);

  await page.goto('/members');
  await page.getByRole('button', { name: 'Revoke access for Casey Coach' }).click();
  await expect(page.getByRole('dialog', { name: 'Revoke access' })).toBeVisible();
  await expectAccessible(page);
});

for (const scenario of [
  {
    path: '/members',
    title: 'Members',
    item: {
      id: 'axe-member',
      displayName: 'Sample member',
      email: 'member@example.org',
      status: 'active',
      isAdministrator: false,
      invitedAt: receiptCreatedAt,
      version: 1,
    },
    cell: 'Sample member',
    action: 'Revoke access for Sample member',
  },
  {
    path: '/teams',
    title: 'Teams',
    item: { id: 'axe-team', name: 'Sample team', archived: false, version: 1 },
    cell: 'Sample team',
    action: 'Archive team Sample team',
  },
  {
    path: '/media',
    list: '/videos',
    title: 'Media',
    item: receiptVideo,
    cell: receiptVideo.originalFileName,
    action: `Delete video ${receiptVideo.originalFileName} of ${receiptVideo.matchTitle}`,
  },
  {
    path: '/analyses',
    title: 'Processing status',
    item: receiptAnalysis,
    cell: receiptAnalysis.videoFileName,
    action: `Delete overlay video of ${receiptAnalysis.videoFileName}`,
  },
  {
    path: '/staff-managers',
    title: 'Staff Managers',
    item: {
      id: 'axe-manager',
      displayName: 'Sample Staff Manager',
      contactEmail: 'manager@example.org',
      status: 'active',
      registeredAt: receiptCreatedAt,
    },
    cell: 'Sample Staff Manager',
    action: 'Show jobs of Sample Staff Manager',
  },
  {
    path: '/email-deliveries',
    title: 'Email deliveries',
    item: receiptDelivery,
    cell: receiptDelivery.recipient,
    action: `Retry email to ${receiptDelivery.recipient}`,
  },
  {
    path: '/access-denials',
    title: 'Access denials',
    item: {
      id: 'axe-denial',
      occurredAt: receiptCreatedAt,
      callerKind: 'member',
      operation: 'GET /api/management/v1/teams',
      reason: 'forbidden',
    },
    cell: 'GET /api/management/v1/teams',
  },
]) {
  test(`${scenario.title} first-page results have no WCAG 2.2 AA violations`, async ({ page }) => {
    const { promise: requested, resolve: markRequested } = deferred();
    const { promise: released, resolve: release } = deferred();
    const management = '**/api/management/v1';
    await page.route(`${management}/me`, (route) => route.fulfill({ json: redirectAdmin }));
    await page.route(`${management}${scenario.list ?? scenario.path}?*`, async (route) => {
      markRequested();
      await released;
      await route.fulfill({ json: { items: [scenario.item], nextCursor: null } });
    });
    const main = page.getByRole('main');
    const cell = page.getByRole('cell', { name: scenario.cell, exact: true });
    const row = main.getByRole('row').filter({ has: cell });
    try {
      await page.goto(scenario.path);
      await expect(main.getByRole('heading', { level: 1, name: scenario.title })).toBeVisible();
      await expect(page).toHaveTitle(`${scenario.title} – Herberger club administration`);
      await requested;
      await expect(main.getByText('Loading…', { exact: true })).toBeVisible();
      await expect(row).toHaveCount(0);
    } finally {
      release();
    }
    await expect(row).toBeVisible();
    if (scenario.action !== undefined) {
      await expect(row.getByRole('button', { name: scenario.action, exact: true })).toBeVisible();
    }
    await expectAccessible(page);
  });
}

for (const [session, status] of [
  ['signed out', 401],
  ['administrator', 200],
  ['non-administrator', 403],
  ['session unavailable', 503],
] as const) {
  test(`the unknown-address page has no WCAG 2.2 AA violations (${session})`, async ({ page }) => {
    await page.route('**/api/management/v1/me', (route) =>
      status === 200
        ? route.fulfill({ json: redirectAdmin })
        : route.fulfill(
            status === 403
              ? {
                  status,
                  json: {
                    type: 'https://herberger.app/problems/forbidden',
                    title: 'Forbidden',
                    status: 403,
                    detail:
                      'Your account doesn’t have administrator access. Ask Ada Admin, one of the club’s administrators, if you need it.',
                    contact: 'Ada Admin',
                  },
                }
              : { status },
          ),
    );
    await openManagementDocument(page, unknownManagementPath, 'Page not found');
    const main = page.getByRole('main');
    switch (status) {
      case 401:
        await expect(main.getByRole('link', { name: 'Sign in', exact: true })).toBeVisible();
        break;
      case 200:
        await expect(main.getByText('Use the menu to go to a section of club administration.')).toBeVisible();
        await expect(
          page.getByRole('navigation', { name: 'Administration' }).getByRole('link', { name: 'Members' }),
        ).toBeVisible();
        break;
      case 403:
        await expect(
          main.getByText('Ask Ada Admin, one of the club’s administrators, if you need access.'),
        ).toBeVisible();
        break;
      case 503:
        await expect(main.getByRole('button', { name: 'Try again' })).toBeEnabled();
        break;
    }
    await expectAccessible(page);
  });
}

test('there are no coaching screens, and a coach is told whom to ask', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password, { sessionStatus: 200, heading: 'Members' });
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
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
  await signIn(page, coach.email, coach.password, { sessionStatus: 403, heading: 'No permission' });
  await expect(page.getByText(/^Ask .+, one of the club’s administrators, if you need access\.$/)).toBeVisible();
  await expectAccessible(page);
});
