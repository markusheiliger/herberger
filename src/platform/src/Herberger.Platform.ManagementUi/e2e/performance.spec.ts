import { randomUUID } from 'node:crypto';
import { expect, test, type Locator, type Page, type Route } from '@playwright/test';
import type {
  AccessDenial,
  EmailDelivery,
  ManagedAnalysis,
  ManagedVideo,
  ManagerAttempt,
  Me,
  Member,
  StaffManager,
  StaffManagerRegistered,
  Team,
} from '../src/api/types';
import {
  accountTimingLinksVariable,
  administrator,
  baseURL,
  coach,
  failedAnalysisLinkVariable,
  timingSamples,
  type AccountTimingLinks,
} from './environment';

interface Timing {
  acknowledgement: number;
  result: number;
}

interface Signal {
  selector: string;
  text: string | RegExp;
}

function filterCompletion(statusSelector: string, empty = false): Signal {
  return {
    // Match the notice itself, not a container whose text could be clipped in a hidden child.
    selector: `${statusSelector}:not(:has(*))`,
    text: empty ? 'Filter applied. No items matched on load.' : 'Filter applied.',
  };
}

async function measure(
  control: Locator,
  result: Signal,
  options: {
    pending?: Signal;
    pendingControlText?: string;
    transition?: Signal;
    value?: string;
    requirePending?: boolean;
    allowRepeatedResult?: boolean;
  } = {},
): Promise<Timing> {
  const value = options.value;
  const measurement = await control.evaluateHandle(
    (element, { result, pending, pendingControlText, transition, event, requirePending, allowRepeatedResult }) => {
      const done = new Promise<Timing>((resolve, reject) => {
        const visible = (target: Element) =>
          target.getClientRects().length > 0 && getComputedStyle(target).visibility === 'visible';
        const shown = ({ selector, text }: Signal) =>
          Array.from(document.querySelectorAll(selector)).some((target) => {
            const content = target.textContent?.trim() ?? '';
            return (typeof text === 'string' ? content === text : text.test(content)) && visible(target);
          });
        element.addEventListener(
          event,
          () => {
            const started = performance.now();
            let resultCleared = !shown(result);
            if (!resultCleared && !allowRepeatedResult) {
              reject(new Error(`Final result was already visible before the action: ${result.text}`));
              return;
            }
            let acknowledgement = Number.POSITIVE_INFINITY;
            let transitioned = transition === undefined;
            const busyControl = () =>
              element.getAttribute('aria-busy') === 'true' &&
              visible(element) &&
              (pendingControlText === undefined || element.textContent?.trim() === pendingControlText);
            if (pendingControlText !== undefined && busyControl()) {
              reject(new Error(`Pending feedback was already visible before the action: ${pendingControlText}`));
              return;
            }
            const sample = () => {
              const elapsed = performance.now() - started;
              const resultVisible = shown(result);
              if (
                (pendingControlText === undefined || !resultVisible) &&
                ((pending !== undefined && shown(pending)) || (busyControl() && (!requirePending || !pending)))
              ) {
                acknowledgement = Math.min(acknowledgement, elapsed);
              }
              if (transition !== undefined && Number.isFinite(acknowledgement) && shown(transition)) {
                transitioned = true;
              }
              if (!resultVisible) resultCleared = true;
              if (resultVisible && resultCleared) {
                if (!transitioned) {
                  reject(new Error(`No visible pending transition: ${transition?.text}`));
                  return;
                }
                resolve({
                  acknowledgement: requirePending ? acknowledgement : Math.min(acknowledgement, elapsed),
                  result: elapsed,
                });
              } else if (elapsed >= 5000) {
                reject(new Error(`No visible final result: ${result.text}`));
              } else {
                requestAnimationFrame(sample);
              }
            };
            requestAnimationFrame(sample);
          },
          { capture: true, once: true },
        );
      });
      return { done };
    },
    {
      result,
      pending: options.pending,
      pendingControlText: options.pendingControlText,
      transition: options.transition,
      event: value === undefined ? 'click' : 'change',
      requirePending: options.requirePending,
      allowRepeatedResult: options.allowRepeatedResult,
    },
  );
  try {
    if (value === undefined) {
      await control.click();
    } else {
      await control.selectOption(value);
    }
    return await measurement.evaluate(({ done }) => done);
  } finally {
    await measurement.dispose();
  }
}

test('opening the coach-assignment editor meets the initial read budgets', async ({ page }) => {
  const team = { id: 'timed-roster', name: 'Timed roster', archived: false, version: 1 };
  const member = { id: 'assigned-coach', displayName: 'Assigned coach', status: 'active', isAdministrator: false };
  const teamPath = `/api/management/v1/teams/${team.id}`;
  const teamReads: number[] = [];
  let assignmentReads = 0;
  let memberReads = 0;
  const timings: Array<Timing & { action: string }> = [];
  const dialog = page.getByRole('dialog', { name: `Coaches of ${team.name}` });
  const save = dialog.getByRole('button', { name: 'Save coaches' });
  const pending = { selector: 'dialog[open] [role="status"]', text: 'Loading assigned coaches…' };
  const loadingMembers = { selector: 'dialog[open] .list-status', text: 'Loading eligible members…' };
  const alert = 'dialog[open] [role="alert"]';
  const results = {
    'roster changed': {
      selector: alert,
      text: 'The team changed while assignments were loading. Retry assignments to load the current roster.',
    },
    'eligible members unavailable': {
      selector: alert,
      text: 'Eligible members could not be loaded. Try again to continue choosing coaches.',
    },
    'choices loaded': {
      selector:
        'dialog[open] form:has(button[type="submit"]:enabled[aria-disabled="false"]) input:checked:enabled + label',
      text: member.displayName,
    },
  };
  let outcome: keyof typeof results;
  const list = (items: unknown[]) => ({ json: { items, nextCursor: null } });

  await page.route('**/api/management/v1/me', (route) =>
    route.fulfill({ json: { ...member, id: 'timing-admin', isAdministrator: true } }),
  );
  await page.route('**/api/management/v1/teams?*', (route) => route.fulfill(list([team])));
  await page.route(
    (url) => url.pathname === teamPath,
    async (route) => {
      const version = outcome === 'roster changed' && assignmentReads > 0 ? team.version + 1 : team.version;
      teamReads.push(version);
      // Let the frame-based measurement see pending feedback before the mocked response arrives.
      if (teamReads.length === 1) await allowPendingPaint(page);
      return route.fulfill({ json: { ...team, version } });
    },
  );
  await page.route(
    (url) => url.pathname === `${teamPath}/coaches`,
    (route) => {
      expect(teamReads).toEqual([team.version]);
      assignmentReads++;
      return route.fulfill(list([{ memberId: member.id, displayName: member.displayName }]));
    },
  );
  await page.route(
    (url) => url.pathname === '/api/management/v1/members',
    async (route) => {
      expect(teamReads).toEqual([team.version, team.version]);
      expect(assignmentReads).toBe(1);
      const query = new URL(route.request().url()).searchParams;
      expect(query.get('eligibleForCoaching')).toBe('true');
      expect(query.has('cursor')).toBe(false);
      memberReads++;
      await allowPendingPaint(page);
      return outcome === 'eligible members unavailable'
        ? route.fulfill({ status: 503 })
        : route.fulfill(list([member]));
    },
  );

  for (let sample = 0; sample < timingSamples; sample++) {
    for (outcome of ['roster changed', 'eligible members unavailable', 'choices loaded'] as const) {
      teamReads.length = 0;
      assignmentReads = 0;
      memberReads = 0;
      await page.goto('/teams');
      const timing = await measure(
        page.getByRole('button', { name: `Edit coaches of ${team.name}` }),
        results[outcome],
        {
          pending,
          requirePending: true,
          transition: outcome === 'roster changed' ? undefined : loadingMembers,
        },
      );
      timings.push({ action: `initial coach editor: ${outcome}`, ...timing });

      expect(teamReads).toEqual([team.version, outcome === 'roster changed' ? team.version + 1 : team.version]);
      expect(assignmentReads).toBe(1);
      expect(memberReads).toBe(outcome === 'roster changed' ? 0 : 1);
      if (outcome === 'choices loaded') {
        await expect(dialog.getByRole('checkbox', { name: member.displayName })).toBeChecked();
        await expect(save).toBeEnabled();
      } else {
        const retry = outcome === 'roster changed' ? 'Retry assignments' : 'Retry members';
        await expect(dialog.getByRole('button', { name: retry })).toBeEnabled();
        await expect(save).toBeDisabled();
      }
    }
  }
  expectWithinBudget(timings);
});

const pagedReadFailure = 'The list could not be loaded. Wait a moment and try again.';
const fixtureDate = '2026-01-01T00:00:00Z';

function unavailableList(route: Route) {
  return route.fulfill({
    status: 503,
    contentType: 'application/problem+json',
    json: {
      type: 'https://herberger.app/problems/dependency-unavailable',
      title: 'A required service is unavailable.',
      status: 503,
      detail: pagedReadFailure,
    },
  });
}

async function mockPagedReadSession(page: Page) {
  await page.route('**/api/management/v1/me', (route) =>
    route.fulfill({
      json: { id: 'timing-admin', displayName: 'Timing administrator', status: 'active', isAdministrator: true },
    }),
  );
}

async function allowPendingPaint(page: Page) {
  // Keep an immediate fixture response from replacing the pending state before the frame observer samples it.
  await page.evaluate(
    () => new Promise<void>((done) => requestAnimationFrame(() => requestAnimationFrame(() => done()))),
  );
}

const clipboardRegistration: StaffManagerRegistered = {
  id: 'clipboard-manager',
  displayName: 'Clipboard Manager',
  contactEmail: 'clipboard@example.org',
  status: 'active',
  registeredAt: fixtureDate,
  secret: 'hm_clipboard-test-fixture',
};
const clipboardPending = { selector: 'dialog[open] [role="status"]', text: 'Copying secret.' };
const clipboardRejected = "Copying didn't work. Select the secret and copy it.";

async function openClipboardDialog(page: Page) {
  const managers = '**/api/management/v1/staff-managers';
  await mockPagedReadSession(page);
  await page.route(`${managers}?*`, (route) => route.fulfill({ json: { items: [], nextCursor: null } }));
  await page.route(managers, (route) => route.fulfill({ status: 201, json: clipboardRegistration }));
  await page.goto('/staff-managers');
  await page.getByLabel(/^Name/).fill(clipboardRegistration.displayName);
  await page.getByLabel(/^Contact email/).fill(clipboardRegistration.contactEmail);
  await page.getByRole('button', { name: 'Register Staff Manager' }).click();
  const dialog = page.getByRole('dialog', { name: `Secret for ${clipboardRegistration.displayName}` });
  await expect(dialog).toBeVisible();
  return dialog;
}

test('rejected Staff Manager secret copies meet the feedback budgets', async ({ page }) => {
  const dialog = await openClipboardDialog(page);
  await page.evaluate(() => {
    navigator.clipboard.writeText = async () => {
      // Give the frame observer a chance to see pending feedback before rejecting.
      await new Promise<void>((done) => requestAnimationFrame(() => requestAnimationFrame(() => done())));
      throw new DOMException('Clipboard unavailable', 'NotAllowedError');
    };
  });
  const copy = dialog.getByRole('button', { name: 'Copy secret', exact: true });
  const timings: Array<Timing & { action: string }> = [];
  for (let sample = 0; sample < timingSamples; sample++) {
    timings.push({
      action: `rejected secret copy ${sample + 1}`,
      ...(await measure(
        copy,
        { selector: 'dialog[open] [role="alert"]', text: clipboardRejected },
        {
          pending: clipboardPending,
          pendingControlText: 'Copying…',
          requirePending: true,
          allowRepeatedResult: sample > 0,
        },
      )),
    });
    await expect(dialog.getByRole('status')).toBeEmpty();
    await expect(dialog).not.toContainText(clipboardRegistration.secret);
  }
  expectWithinBudget(timings);
});

test('immediate Staff Manager secret copy success shows fresh feedback on each attempt', async ({ page }) => {
  const dialog = await openClipboardDialog(page);
  await page.evaluate(() => {
    const written = Promise.resolve();
    navigator.clipboard.writeText = () => written;
  });

  const copy = dialog.getByRole('button', { name: 'Copy secret', exact: true });
  const status = dialog.getByRole('status');
  const timings: Array<Timing & { action: string }> = [];
  await expect(status).toBeEmpty();
  for (const attempt of [1, 2]) {
    timings.push({
      action: `successful secret copy ${attempt}`,
      ...(await measure(
        copy,
        { selector: clipboardPending.selector, text: 'Copied.' },
        {
          pending: clipboardPending,
          pendingControlText: 'Copying…',
          requirePending: true,
          allowRepeatedResult: attempt === 2,
        },
      )),
    });
    await expect(status).toHaveText('Copied.');
    await expect(copy).toBeFocused();
    await expect(copy).toBeEnabled();
    await expect(dialog).not.toContainText(clipboardRegistration.secret);
  }
  expectWithinBudget(timings);
});

for (const failure of ['missing Clipboard API', 'synchronous writeText error'] as const) {
  test(`immediate Staff Manager secret copy failure (${failure}) shows fresh feedback on each attempt`, async ({
    page,
  }) => {
    const dialog = await openClipboardDialog(page);
    await page.evaluate((failure) => {
      if (failure === 'missing Clipboard API') {
        Object.defineProperty(navigator, 'clipboard', { value: undefined });
      } else {
        navigator.clipboard.writeText = () => {
          throw new DOMException('Clipboard unavailable', 'NotAllowedError');
        };
      }
    }, failure);

    const copy = dialog.getByRole('button', { name: 'Copy secret', exact: true });
    const alert = dialog.getByRole('alert');
    const timings: Array<Timing & { action: string }> = [];
    await expect(alert).toBeEmpty();
    for (const attempt of [1, 2]) {
      timings.push({
        action: `${failure}, attempt ${attempt}`,
        ...(await measure(
          copy,
          { selector: 'dialog[open] [role="alert"]', text: clipboardRejected },
          {
            pending: clipboardPending,
            pendingControlText: 'Copying…',
            requirePending: true,
            allowRepeatedResult: attempt === 2,
          },
        )),
      });
      await expect(alert).toHaveText(clipboardRejected);
      await expect(copy).toBeFocused();
      await expect(copy).toBeEnabled();
      await expect(dialog).not.toContainText(clipboardRegistration.secret);
    }
    expectWithinBudget(timings);

    const secret = dialog.getByLabel('Secret', { exact: true });
    await secret.focus();
    expect(await secret.evaluate((input: HTMLInputElement) => [input.selectionStart, input.selectionEnd])).toEqual([
      0,
      clipboardRegistration.secret.length,
    ]);
    await expect(secret).toHaveValue(clipboardRegistration.secret);
  });
}

for (const lateOutcome of ['success', 'rejection'] as const) {
  test(`a stalled Staff Manager secret copy keeps manual guidance after late ${lateOutcome}`, async ({ page }) => {
    await page.clock.install({ time: new Date(fixtureDate) });
    const dialog = await openClipboardDialog(page);
    const clipboard = await page.evaluateHandle((outcome) => {
      let writes = 0;
      let finish!: () => void;
      const promise = new Promise<void>((resolve, reject) => {
        finish =
          outcome === 'success' ? resolve : () => reject(new DOMException('Clipboard unavailable', 'NotAllowedError'));
      });
      navigator.clipboard.writeText = () => {
        writes++;
        return promise;
      };
      return { writes: () => writes, finish };
    }, lateOutcome);
    const status = dialog.getByRole('status');
    const alert = dialog.getByRole('alert');
    const copy = dialog.getByRole('button', { name: 'Copy secret', exact: true });
    const copying = dialog.getByRole('button', { name: 'Copying…', exact: true });
    const guidance = 'Copying could not be confirmed. Select the secret and copy it manually.';
    try {
      await page.clock.pauseAt(await page.evaluate(() => Date.now() + 5000));
      await expect(alert).toBeEmpty();
      await copy.press('Enter');
      await page.clock.runFor(100);
      await expect(status).toBeVisible();
      await expect(status).toHaveText(clipboardPending.text);
      await expect(copying).toHaveAttribute('aria-busy', 'true');

      await page.clock.runFor(4899);
      await expect(status).toBeVisible();
      await expect(status).toHaveText(clipboardPending.text);
      await expect(alert).toBeEmpty();
      await page.clock.runFor(1);
      await expect(alert).toBeVisible();
      await expect(alert).toHaveText(guidance);
      await expect(status).toBeEmpty();
      await expect(dialog.getByLabel('Secret', { exact: true })).toHaveValue(clipboardRegistration.secret);
      await expect(dialog).not.toContainText(clipboardRegistration.secret);

      await expect(copy).toBeDisabled();
      await copy.press('Enter');
      expect(await clipboard.evaluate(({ writes }) => writes())).toBe(1);
      await clipboard.evaluate(({ finish }) => finish());
      await expect(copy).toBeEnabled();
      await expect(alert).toHaveText(guidance);
      await expect(status).toBeEmpty();
      expect(await clipboard.evaluate(({ writes }) => writes())).toBe(1);
    } finally {
      await clipboard.dispose();
    }
  });
}

test('opening Staff Manager job history meets the paged read budgets', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const manager: StaffManager = {
    id: 'history-manager',
    displayName: 'History Manager',
    contactEmail: 'history@example.org',
    status: 'active',
    registeredAt: fixtureDate,
  };
  const attempt: ManagerAttempt = {
    id: 'history-attempt',
    jobId: 'history-job',
    jobKind: 'render',
    attemptNumber: 1,
    claimedAt: fixtureDate,
  };
  const dialog = page.getByRole('dialog', { name: `Jobs of ${manager.displayName}` });
  const opener = page.getByRole('button', { name: `Show jobs of ${manager.displayName}` });
  const pending = { selector: 'dialog[open] .list-status', text: 'Loading…' };
  const results = {
    loaded: { selector: 'dialog[open] tbody td', text: 'Rendering, attempt 1' },
    empty: {
      selector: 'dialog[open] .empty',
      text: "This Staff Manager hasn't claimed any jobs yet. Jobs appear here after it claims work.",
    },
    unavailable: { selector: 'dialog[open] .table-wrap button:enabled', text: 'Try again' },
  };
  let outcome: keyof typeof results;
  await mockPagedReadSession(page);
  await page.route('**/api/management/v1/staff-managers?*', (route) =>
    route.fulfill({ json: { items: [manager], nextCursor: null } }),
  );
  await page.route(`**/api/management/v1/staff-managers/${manager.id}/attempts?*`, async (route) => {
    await allowPendingPaint(page);
    return outcome === 'unavailable'
      ? unavailableList(route)
      : route.fulfill({ json: { items: outcome === 'loaded' ? [attempt] : [], nextCursor: null } });
  });

  await page.goto('/staff-managers');
  for (let sample = 0; sample < timingSamples; sample++) {
    for (outcome of ['loaded', 'empty', 'unavailable'] as const) {
      timings.push({
        action: `open job history: ${outcome}`,
        ...(await measure(opener, results[outcome], { pending, requirePending: true })),
      });
      if (outcome === 'unavailable') {
        await expect(dialog.getByRole('alert')).toHaveText(pagedReadFailure);
        await expect(dialog.getByRole('button', { name: 'Try again' })).toBeEnabled();
      }
      await dialog.getByRole('button', { name: 'Close', exact: true }).click();
      await expect(opener).toBeFocused();
    }
  }
  expectWithinBudget(timings);
});

test('switching Processing stages meets the paged read budgets', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const baseAnalysis: ManagedAnalysis = {
    id: 'stage-analysis',
    videoId: 'stage-video',
    videoFileName: 'initial-stage.mkv',
    matchId: 'stage-match',
    matchTitle: 'Stage match',
    teamName: 'Stage team',
    requestedByName: 'Stage coach',
    stage: 'completed',
    stageChangedAt: fixtureDate,
    createdAt: fixtureDate,
    artifacts: [],
  };
  const completedFile = 'completed-stage.mkv';
  const table = 'main .table-wrap';
  const pending = { selector: `${table} .list-status`, text: 'Loading…' };
  const cases = [
    { value: 'completed', result: filterCompletion(pending.selector) },
    { value: 'waiting', result: filterCompletion(pending.selector, true) },
    { value: 'failed', result: { selector: `${table} button:enabled`, text: 'Try again' } },
  ];
  await mockPagedReadSession(page);
  await page.route('**/api/management/v1/analyses?*', async (route) => {
    const stage = new URL(route.request().url()).searchParams.get('stage');
    if (stage !== null) await allowPendingPaint(page);
    if (stage === 'failed') return unavailableList(route);
    const items =
      stage === 'waiting'
        ? []
        : [stage === 'completed' ? { ...baseAnalysis, videoFileName: completedFile } : baseAnalysis];
    return route.fulfill({ json: { items, nextCursor: null } });
  });

  const filter = page.getByLabel('Show', { exact: true });
  await page.goto('/analyses');
  await expect(page.getByRole('cell', { name: baseAnalysis.videoFileName })).toBeVisible();
  await filter.focus();
  for (let sample = 0; sample < timingSamples; sample++) {
    for (const { value, result } of cases) {
      timings.push({
        action: `switch Processing to ${value}`,
        ...(await measure(filter, result, { value, pending, transition: pending, requirePending: true })),
      });
      await expect(page.getByRole('cell', { name: baseAnalysis.videoFileName })).toHaveCount(0);
      if (value === 'failed') {
        await expect(page.locator(table).getByRole('alert')).toHaveText(pagedReadFailure);
        await expect(page.locator(table).getByRole('button', { name: 'Try again' })).toBeEnabled();
      } else if (value === 'waiting') {
        await expect(page.locator(`${table} .empty`)).toHaveText(
          'Nothing is in this stage. Choose Everything under Show to view all stages.',
        );
      } else {
        await expect(page.getByRole('cell', { name: completedFile, exact: true })).toBeVisible();
      }
      await expect(filter).toBeFocused();
    }
  }
  expectWithinBudget(timings);
});

for (const picker of [false, true]) {
  test(`${picker ? 'coach picker' : 'shared data table'} later page loads and retries meet the budgets`, async ({
    page,
  }) => {
    const timings: Array<Timing & { action: string }> = [];
    const team: Team = {
      id: 'picker-team',
      name: 'Picker team',
      archived: false,
      createdAt: fixtureDate,
      version: 1,
      coachAssignmentVersion: 1,
    };
    const lastTeam = { ...team, id: 'last-team', name: 'Last team' };
    const first = { id: 'first-coach', displayName: 'First coach', status: 'active', isAdministrator: false };
    const last = { ...first, id: 'last-coach', displayName: 'Last coach' };
    const scope = picker ? 'dialog[open]' : 'main .table-wrap';
    const list = page.locator(scope);
    const status = `${scope} .list-status`;
    const pending = { selector: status, text: picker ? 'Loading eligible members…' : 'Loading…' };
    const load = list.getByRole('button', { name: picker ? 'Load more members' : 'Load more', exact: true });
    const retryLabel = picker ? 'Retry members' : 'Retry loading more';
    const retry = list.getByRole('button', { name: retryLabel, exact: true });
    const firstCoach = list.getByRole('checkbox', { name: first.displayName });
    const finalItem = picker
      ? list.getByRole('checkbox', { name: last.displayName })
      : list.getByRole('row').filter({ has: page.getByRole('cell', { name: lastTeam.name, exact: true }) });
    const emptyFocus = picker ? list.getByRole('group') : list.locator('caption');
    const cursor = 'next-page';
    const firstTeam = page.getByRole('cell', { name: team.name, exact: true });
    const editCoaches = page.getByRole('button', { name: `Edit coaches of ${team.name}` });
    const waitForFirstPage = (resource: 'teams' | 'members') =>
      page.waitForResponse((response) => {
        const { pathname, searchParams } = new URL(response.url());
        return (
          response.request().method() === 'GET' &&
          pathname === `/api/management/v1/${resource}` &&
          !searchParams.has('cursor')
        );
      });
    let outcome: 'loaded' | 'empty' | 'retry';
    const cursors: string[] = [];
    await mockPagedReadSession(page);
    if (picker) {
      await page.route('**/api/management/v1/teams?*', (route) =>
        route.fulfill({ json: { items: [team], nextCursor: null } }),
      );
      await page.route(`**/api/management/v1/teams/${team.id}`, (route) => route.fulfill({ json: team }));
      await page.route(`**/api/management/v1/teams/${team.id}/coaches?*`, (route) =>
        route.fulfill({ json: { items: [{ memberId: last.id }], nextCursor: null } }),
      );
    }
    await page.route(`**/api/management/v1/${picker ? 'members' : 'teams'}?*`, async (route) => {
      const query = new URL(route.request().url()).searchParams;
      if (picker) expect(query.get('eligibleForCoaching')).toBe('true');
      const requested = query.get('cursor');
      if (requested === null) {
        return route.fulfill({ json: { items: [picker ? first : team], nextCursor: cursor } });
      }
      expect(requested).toBe(cursor);
      cursors.push(requested);
      await allowPendingPaint(page);
      if (outcome === 'retry' && cursors.length === 1) return unavailableList(route);
      return route.fulfill({
        json: { items: outcome === 'empty' ? [] : [picker ? last : lastTeam], nextCursor: null },
      });
    });

    for (let sample = 0; sample < timingSamples; sample++) {
      for (outcome of ['loaded', 'empty', 'retry'] as const) {
        // Retire the previous document before a new sample takes ownership of the route fixtures.
        await page.goto('about:blank');
        cursors.length = 0;
        const [teams] = await Promise.all([waitForFirstPage('teams'), page.goto('/teams')]);
        expect(teams.ok()).toBe(true);
        await expect(firstTeam).toBeVisible();
        if (picker) {
          const [members] = await Promise.all([waitForFirstPage('members'), editCoaches.click()]);
          expect(members.ok()).toBe(true);
          await firstCoach.check();
        }
        await expect(load).toBeVisible();
        await expect(load).toBeEnabled();
        await expect(finalItem).toHaveCount(0);
        await load.focus();
        await expect(load).toBeFocused();
        const result = {
          selector: status,
          text:
            outcome === 'empty'
              ? '0 more items loaded. 1 shown. No more items.'
              : '1 more item loaded. 2 shown. No more items.',
        };
        if (outcome === 'retry') {
          timings.push({
            action: 'load later page: unavailable',
            ...(await measure(
              load,
              { selector: `${scope} button:enabled`, text: retryLabel },
              { pending, requirePending: true },
            )),
          });
          const alert = list.getByRole('alert');
          if (picker) {
            const message = 'Eligible members could not be loaded. Try again to continue choosing coaches.';
            await expect(alert.filter({ hasText: message })).toHaveText(message);
          } else {
            await expect(alert).toHaveText(pagedReadFailure);
          }
          await expect(retry).toBeEnabled();
          await expect(retry).toBeFocused();
        }
        timings.push({
          action: outcome === 'retry' ? 'retry later page: loaded' : `load later page: ${outcome}`,
          ...(await measure(outcome === 'retry' ? retry : load, result, { pending, requirePending: true })),
        });
        if (outcome === 'empty') await expect(finalItem).toHaveCount(0);
        if (picker) {
          await expect(firstCoach).toBeChecked();
          if (outcome !== 'empty') await expect(finalItem).toBeChecked();
        } else {
          await expect(firstTeam).toBeVisible();
        }
        await expect(outcome === 'empty' ? emptyFocus : finalItem).toBeFocused();
        expect(cursors).toEqual(outcome === 'retry' ? [cursor, cursor] : [cursor]);
      }
    }
    expectWithinBudget(timings);
  });
}

test('first-page retries and unconfirmed session actions meet the acknowledgement and completion budgets', async ({
  page,
}) => {
  const timings: Array<Timing & { action: string }> = [];
  const team = { id: 'timed-team', name: 'Timed team', archived: false, version: 1 };
  const member = { id: 'timed-coach', displayName: 'Timed coach', status: 'active', isAdministrator: false };
  const list = (items: unknown[]) => ({ json: { items, nextCursor: null } });
  const listError = {
    status: 503,
    contentType: 'application/problem+json',
    json: {
      type: 'https://herberger.app/problems/dependency-unavailable',
      title: 'A required service is unavailable.',
      status: 503,
      detail: 'Teams could not be loaded. Try again.',
    },
  };
  const signInUnavailable = 'We couldn’t check your session. Check your connection and try again.';
  const signOutUnavailable = 'Sign-out could not be confirmed. Check your connection and retry the session check.';
  const signingIn = { selector: 'main button[aria-busy="true"]', text: 'Signing in…' };
  const signingOut = { selector: 'button[aria-busy="true"]', text: 'Signing out…' };
  const checking = { selector: 'main button[aria-busy="true"]', text: 'Checking session…' };
  const unavailable = (text: string) => ({ selector: 'main [role="alert"]', text });
  const signOutFinal = (status: number) =>
    status === 401
      ? { selector: '[role="status"]', text: 'You are signed out.' }
      : { selector: '.notices [role="alert"]', text: 'You are still signed in. Try signing out again.' };
  const nextPaint = () =>
    page.evaluate(() => new Promise<void>((done) => requestAnimationFrame(() => requestAnimationFrame(() => done()))));
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const record = async (
    action: string,
    control: Locator,
    pending: Signal,
    result: Signal,
    allowRepeatedResult = false,
  ) => {
    timings.push({
      action,
      ...(await measure(control, result, { pending, requirePending: true, allowRepeatedResult })),
    });
  };

  let teams = 0;
  let members = 0;
  let sessionChecks = 0;
  let signInPosts = 0;
  let signOutPosts = 0;
  let session: { initial: 401 | 403; results: number[]; pending: Signal } | null = null;
  const signedIn = { ...member, email: administrator.email, isAdministrator: true, notificationEmailsEnabled: true };
  await page.route('**/api/management/v1/teams?*', async (route) => {
    if (++teams === 1) return route.fulfill(listError);
    await nextPaint();
    return route.fulfill(list([team]));
  });
  await page.route(`**/api/management/v1/teams/${team.id}`, (route) => route.fulfill({ json: team }));
  await page.route(`**/api/management/v1/teams/${team.id}/coaches?*`, (route) =>
    route.fulfill(list([{ memberId: member.id }])),
  );
  await page.route('**/api/management/v1/members?*', async (route) => {
    if (session !== null) return route.fulfill(list([]));
    if (++members === 1) return route.fulfill({ status: 503 });
    await nextPaint();
    return route.fulfill(list([]));
  });
  await page.route('**/api/management/v1/auth/sign-in', (route) => {
    expect(route.request().method()).toBe('POST');
    signInPosts++;
    return route.fulfill({ status: 502 });
  });
  await page.route('**/api/management/v1/auth/sign-out', (route) => {
    expect(route.request().method()).toBe('POST');
    signOutPosts++;
    return route.fulfill({ status: 502 });
  });
  await page.route('**/api/management/v1/me', async (route) => {
    if (session === null) return route.fulfill({ json: signedIn });
    const { initial, results, pending } = session;
    const attempt = sessionChecks++;
    if (attempt === 0) return route.fulfill({ status: initial });
    const status = results[attempt - 1];
    expect(status, 'Unexpected extra session check').toBeDefined();
    const visiblePending = attempt === 1 ? pending : checking;
    await expect(page.locator(visiblePending.selector)).toHaveText(visiblePending.text);
    await nextPaint();
    return route.fulfill(status === 200 ? { json: signedIn } : { status });
  });

  for (let sample = 0; sample < timingSamples; sample++) {
    // Retire the previous document before resetting its request script.
    await page.goto('about:blank');
    session = null;
    teams = 0;
    members = 0;
    await page.goto('/teams');
    await expect(page.getByText(listError.json.detail)).toBeVisible();
    await record(
      'retry first page of teams',
      button('Try again'),
      { selector: 'main .list-status', text: 'Loading…' },
      { selector: 'main .list-status', text: 'List loaded.' },
    );
    await expect(page.getByRole('cell', { name: team.name, exact: true })).toBeVisible();
    await button(`Edit coaches of ${team.name}`).click();
    await expect(page.getByText(/Eligible members could not be loaded/)).toBeVisible();
    await record(
      'retry first page of eligible members',
      button('Retry members'),
      { selector: 'dialog[open] .list-status', text: 'Loading eligible members…' },
      { selector: 'dialog[open] .list-status', text: 'No eligible members found.' },
    );
    expect(teams).toBe(2);
    expect(members).toBe(2);

    for (const initialResult of [503, 200]) {
      await page.goto('about:blank');
      session = { initial: 401, results: initialResult === 503 ? [503, 503, 200] : [200], pending: signingIn };
      sessionChecks = 0;
      signInPosts = 0;
      await page.goto('/members');
      await page.getByLabel('Email address').fill(administrator.email);
      await page.getByLabel('Password').fill(administrator.password);
      expect([sessionChecks, signInPosts]).toEqual([1, 0]);
      await record(
        `unconfirmed sign-in: ${initialResult === 503 ? 'unavailable' : 'signed in'}`,
        button('Sign in'),
        signingIn,
        initialResult === 503 ? unavailable(signInUnavailable) : firstPageEmpty,
      );
      if (initialResult === 503) {
        await expect(page).toHaveURL(/\/sign-in$/);
        await record(
          'sign-in session retry: unavailable',
          button('Try again'),
          checking,
          unavailable(signInUnavailable),
          true,
        );
        await record('sign-in session retry: signed in', button('Try again'), checking, firstPageEmpty);
      }
      expect(sessionChecks).toBe(session.results.length + 1);
      expect(signInPosts).toBe(1);
    }

    for (const [initialResult, retryResult] of [[503, 401], [503, 403], [401], [403]]) {
      await page.goto('about:blank');
      session = {
        initial: 403,
        results: retryResult === undefined ? [initialResult] : [503, 503, retryResult],
        pending: signingOut,
      };
      sessionChecks = 0;
      signOutPosts = 0;
      await page.goto('/teams');
      await expect(button('Sign out')).toBeEnabled();
      expect([sessionChecks, signOutPosts]).toEqual([1, 0]);
      await record(
        `unconfirmed sign-out: ${initialResult === 503 ? 'unavailable' : initialResult === 401 ? 'signed out' : 'still signed in'}`,
        button('Sign out'),
        signingOut,
        initialResult === 503 ? unavailable(signOutUnavailable) : signOutFinal(initialResult),
      );
      if (retryResult !== undefined) {
        await record(
          'sign-out session retry: unavailable',
          button('Try again'),
          checking,
          unavailable(signOutUnavailable),
          true,
        );
        await record(
          retryResult === 401 ? 'sign-out session retry: signed out' : 'sign-out session retry: still signed in',
          button('Try again'),
          checking,
          signOutFinal(retryResult),
        );
      }
      expect(sessionChecks).toBe(session.results.length + 1);
      expect(signOutPosts).toBe(1);
    }
  }
  expectWithinBudget(timings);
});

for (const duringSignOut of [false, true]) {
  test(`unknown-address session retries ${duringSignOut ? 'after unconfirmed sign-out' : 'on entry'} meet feedback budgets`, async ({
    page,
  }) => {
    const timings: Array<Timing & { action: string }> = [];
    const signedIn = { id: 'timed-admin', displayName: 'Ada Admin', isAdministrator: true };
    const unavailable = {
      selector: 'main [role="alert"]',
      text: duringSignOut
        ? 'Sign-out could not be confirmed. Check your connection and retry the session check.'
        : 'We couldn’t check your session. Check your connection and try again.',
    };
    const pending = { selector: 'main button[aria-busy="true"]', text: 'Checking session…' };
    const results = [
      {
        status: 200,
        signal: { selector: 'main [role="status"] p', text: 'Use the menu to go to a section of club administration.' },
      },
      {
        status: 401,
        signal: duringSignOut
          ? { selector: '.notices [role="status"]', text: 'You are signed out.' }
          : { selector: 'main a[href="/sign-in"]', text: 'Sign in' },
      },
      {
        status: 403,
        signal: {
          selector: 'main [role="status"] p',
          text: 'Ask Ada Admin, one of the club’s administrators, if you need access.',
        },
      },
      { status: 503, signal: unavailable },
    ];
    const retry = page.getByRole('button', { name: 'Try again', exact: true });
    const signOut = page.getByRole('button', { name: 'Sign out', exact: true });
    const alert = page.locator(unavailable.selector);
    const checksBeforeRetry = duringSignOut ? 2 : 1;
    const meUrl = new URL('/api/management/v1/me', baseURL).href;
    const signOutUrl = new URL('/api/management/v1/auth/sign-out', baseURL).href;
    let scenario: { status: number; checks: number; signOutPosts: number; retryReady: boolean } | undefined;
    await page.route(signOutUrl, (route) => {
      if (scenario === undefined) throw new Error('Sign-out outside a session timing sample.');
      expect(route.request().method()).toBe('POST');
      expect([duringSignOut, scenario.checks, ++scenario.signOutPosts]).toEqual([true, 1, 1]);
      return route.fulfill({ status: 502 });
    });
    await page.route(meUrl, async (route) => {
      if (scenario === undefined) throw new Error('Session check outside a session timing sample.');
      expect(route.request().method()).toBe('GET');
      const { status, retryReady, signOutPosts } = scenario;
      const check = ++scenario.checks;
      if (!retryReady) {
        expect(check, 'Unexpected session check before the initial alert was established').toBeLessThanOrEqual(
          checksBeforeRetry,
        );
        expect(signOutPosts).toBe(duringSignOut && check === 2 ? 1 : 0);
        return route.fulfill(duringSignOut && check === 1 ? { json: signedIn } : { status: 503 });
      }
      expect(check, 'Expected exactly one session check for the timed retry').toBe(checksBeforeRetry + 1);
      await expect(page.locator(pending.selector)).toHaveText(pending.text);
      await allowPendingPaint(page);
      return route.fulfill(
        status === 200
          ? { json: signedIn }
          : status === 403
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
      );
    });

    for (let sample = 0; sample < timingSamples; sample++) {
      for (const { status, signal } of results) {
        await page.goto('about:blank');
        scenario = { status, checks: 0, signOutPosts: 0, retryReady: false };
        const [initial] = await Promise.all([page.waitForResponse(meUrl), page.goto('/unknown-management-page')]);
        expect(initial.status()).toBe(duringSignOut ? 200 : 503);
        if (duringSignOut) {
          const [confirmation] = await Promise.all([page.waitForResponse(meUrl), signOut.click()]);
          expect(confirmation.status()).toBe(503);
        }
        await expect(alert).toHaveText(unavailable.text);
        await expect(alert).toBeVisible();
        await expect(retry).toBeEnabled();
        expect([scenario.checks, scenario.signOutPosts]).toEqual([checksBeforeRetry, duringSignOut ? 1 : 0]);
        scenario.retryReady = true;
        timings.push({
          action: `session retry returning ${status}`,
          ...(await measure(retry, signal, {
            pending,
            pendingControlText: pending.text,
            requirePending: true,
            allowRepeatedResult: status === 503,
          })),
        });
        const redirected = duringSignOut && status === 401;
        await expect(page).toHaveURL(redirected ? /\/sign-in$/ : /\/unknown-management-page$/);
        expect(scenario.checks).toBe(checksBeforeRetry + 1);
        expect(scenario.signOutPosts).toBe(duringSignOut ? 1 : 0);
      }
    }
    expectWithinBudget(timings);
  });
}

const navigationLists = [
  { name: 'Members', path: '/members', resource: 'members' },
  { name: 'Teams', path: '/teams', resource: 'teams' },
  { name: 'Media', path: '/media', resource: 'videos' },
  { name: 'Processing', path: '/analyses', resource: 'analyses' },
  { name: 'Staff Managers', path: '/staff-managers', resource: 'staff-managers' },
  { name: 'Email deliveries', path: '/email-deliveries', resource: 'email-deliveries' },
  { name: 'Access denials', path: '/access-denials', resource: 'access-denials' },
] as const;

const firstPageTable = 'main .table-wrap';
const firstPagePending = { selector: `${firstPageTable} .list-status`, text: 'Loading…' };
const firstPageRow = (text: string): Signal => ({ selector: `${firstPageTable} tbody td`, text });
const firstPageEmpty: Signal = { selector: `${firstPageTable} .empty`, text: /\S/ };
const firstPageFailure = { selector: `${firstPageTable}:has([role="alert"]) button:enabled`, text: 'Try again' };

function firstPageRows(id: string, text: string) {
  const email = `${id}@example.org`;
  return {
    members: {
      id,
      displayName: text,
      email,
      status: 'active',
      isAdministrator: false,
      invitedAt: fixtureDate,
      version: 1,
    } satisfies Member,
    teams: {
      id,
      name: text,
      archived: false,
      createdAt: fixtureDate,
      version: 1,
      coachAssignmentVersion: 1,
    } satisfies Team,
    videos: {
      id,
      originalFileName: text,
      matchId: 'match',
      matchTitle: 'Match',
      teamName: 'Team',
      inspectionState: 'ready',
      sizeBytes: 1024,
      createdAt: fixtureDate,
      version: 1,
    } satisfies ManagedVideo,
    analyses: {
      id,
      videoId: 'video',
      videoFileName: text,
      matchId: 'match',
      matchTitle: 'Match',
      teamName: 'Team',
      requestedByName: 'Coach',
      stage: 'completed',
      stageChangedAt: fixtureDate,
      createdAt: fixtureDate,
      artifacts: [],
    } satisfies ManagedAnalysis,
    'staff-managers': {
      id,
      displayName: text,
      contactEmail: email,
      status: 'active',
      registeredAt: fixtureDate,
    } satisfies StaffManager,
    'email-deliveries': {
      id,
      recipient: text,
      template: 'invitation',
      status: 'sent',
      attemptCount: 1,
      createdAt: fixtureDate,
    } satisfies EmailDelivery,
    'access-denials': {
      id,
      operation: text,
      callerKind: 'member',
      reason: 'forbidden',
      occurredAt: fixtureDate,
    } satisfies AccessDenial,
  };
}

for (const { name, entry, path, resource } of [
  { ...navigationLists[0], name: 'default Members landing', entry: '/sign-in' },
  ...navigationLists.map((destination) => ({ ...destination, entry: destination.path })),
]) {
  test(`sign-in continuations to ${name} meet the initial list read budgets`, async ({ page }) => {
    const signIn = page.getByRole('button', { name: 'Sign in', exact: true });
    const retry = page.getByRole('button', { name: 'Try again', exact: true });
    const signedIn = {
      id: 'timing-admin',
      displayName: 'Timing administrator',
      email: administrator.email,
      isAdministrator: true,
      notificationEmailsEnabled: true,
    };
    const flows = ['ordinary sign-in', 'unconfirmed sign-in', 'manual session check'] as const;
    const outcomes = ['loaded', 'empty', 'unavailable'] as const;
    const timings = Object.fromEntries(flows.map((flow) => [flow, [] as Array<Timing & { action: string }>]));
    const meUrl = '**/api/management/v1/me';
    let flow: (typeof flows)[number];
    let outcome: (typeof outcomes)[number];
    let rowId = '';
    let rowText = '';
    let signInPosts = 0;
    let sessionChecks = 0;
    let reads = 0;

    await page.route('**/api/management/v1/auth/sign-in', async (route) => {
      expect(route.request().method()).toBe('POST');
      signInPosts++;
      await allowPendingPaint(page);
      return route.fulfill({ status: flow === 'ordinary sign-in' ? 204 : 502 });
    });
    await page.route(meUrl, async (route) => {
      // Entry checks are always signed out; only the sign-in action starts the measured session script.
      if (signInPosts === 0) return route.fulfill({ status: 401 });
      const check = ++sessionChecks;
      await allowPendingPaint(page);
      return flow === 'manual session check' && check === 1
        ? route.fulfill({ status: 503 })
        : route.fulfill({ json: signedIn });
    });
    await page.route(
      (url) => url.pathname === `/api/management/v1/${resource}`,
      async (route) => {
        expect(route.request().method()).toBe('GET');
        expect(new URL(route.request().url()).searchParams.has('cursor')).toBe(false);
        expect([signInPosts, sessionChecks, ++reads]).toEqual([1, flow === 'manual session check' ? 2 : 1, 1]);
        await allowPendingPaint(page);
        if (outcome === 'unavailable') return unavailableList(route);
        const items = outcome === 'loaded' ? [firstPageRows(rowId, rowText)[resource]] : [];
        return route.fulfill({ json: { items, nextCursor: null } });
      },
    );

    for (let sample = 0; sample < timingSamples; sample++) {
      for (flow of flows) {
        for (outcome of outcomes) {
          await page.goto('about:blank');
          rowId = `first-page-${sample}-${flows.indexOf(flow)}`;
          rowText = `${rowId}@example.org`;
          signInPosts = sessionChecks = reads = 0;
          const [initialSession] = await Promise.all([page.waitForResponse(meUrl), page.goto(entry)]);
          expect(initialSession.status()).toBe(401);
          await expect(page).toHaveURL('/sign-in');
          await expect(signIn).toBeVisible();
          await page.getByLabel('Email address').fill(administrator.email);
          await page.getByLabel('Password').fill(administrator.password);
          await expect(signIn).toBeEnabled();
          expect([signInPosts, sessionChecks, reads]).toEqual([0, 0, 0]);
          if (flow === 'manual session check') {
            await signIn.click();
            await expect(page.getByRole('heading', { name: 'Session unavailable' })).toBeVisible();
            await expect(retry).toBeEnabled();
            expect([signInPosts, sessionChecks, reads]).toEqual([1, 1, 0]);
          }

          const manual = flow === 'manual session check';
          const result =
            outcome === 'loaded' ? firstPageRow(rowText) : outcome === 'empty' ? firstPageEmpty : firstPageFailure;
          timings[flow].push({
            action: `${flow} to ${name}: ${outcome}`,
            ...(await measure(manual ? retry : signIn, result, {
              pendingControlText: manual ? 'Checking session…' : 'Signing in…',
              requirePending: true,
              transition: firstPagePending,
            })),
          });
          await expect(page).toHaveURL(path);
          expect([signInPosts, sessionChecks, reads]).toEqual([1, manual ? 2 : 1, 1]);
          if (outcome === 'unavailable') {
            await expect(page.locator(firstPageTable).getByRole('alert')).toHaveText(pagedReadFailure);
          }
        }
      }
    }
    for (const flow of flows) expectWithinBudget(timings[flow]);
  });
}

async function checkInitialListNavigation(
  page: Page,
  action: string,
  resource: string,
  openOrigin: () => Promise<Locator>,
  fixture?: { row: (sample: number) => ManagedAnalysis; empty: string },
) {
  const timings: Array<Timing & { action: string }> = [];
  const table = firstPageTable;
  const pending = firstPagePending;
  const results: Record<'loaded' | 'empty' | 'unavailable', Signal> = {
    loaded: { selector: `${table} :is(tbody tr, .empty)`, text: /\S/ },
    empty: fixture ? { ...firstPageEmpty, text: fixture.empty } : firstPageEmpty,
    unavailable: firstPageFailure,
  };
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(administrator.email);
  await page.getByLabel('Password').fill(administrator.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Members', exact: true })).toBeVisible();
  let destination = await openOrigin();

  let outcome: keyof typeof results = 'loaded';
  let row: ManagedAnalysis | undefined;
  let reads = 0;
  await page.route(
    (url) => url.pathname === `/api/management/v1/${resource}`,
    async (route) => {
      expect(new URL(route.request().url()).searchParams.has('cursor')).toBe(false);
      reads++;
      await allowPendingPaint(page);
      if (outcome === 'unavailable') return unavailableList(route);
      if (outcome === 'loaded' && row === undefined) return route.continue();
      return route.fulfill({ json: { items: outcome === 'loaded' ? [row] : [], nextCursor: null } });
    },
  );

  for (let sample = 0; sample < timingSamples; sample++) {
    row = fixture?.row(sample);
    for (outcome of ['loaded', 'empty', 'unavailable'] as const) {
      await expect(page.locator(pending.selector).filter({ hasText: /^Loading…$/ })).toBeHidden();
      reads = 0;
      const result =
        outcome === 'loaded' && row ? { selector: `${table} tbody td`, text: row.videoFileName } : results[outcome];
      const timing = await measure(destination, result, { pending, requirePending: true });
      timings.push({ action: `${action}: ${outcome}`, ...timing });
      if (outcome === 'unavailable') {
        await expect(page.locator(table).getByRole('alert')).toHaveText(pagedReadFailure);
      }
      expect(reads).toBe(1);
      destination = await openOrigin();
    }
  }
  expectWithinBudget(timings);
}

for (const { name, resource } of navigationLists) {
  test(`opening ${name} from the main navigation meets the initial list read budgets`, async ({ page }) => {
    const navigation = page.getByRole('navigation', { name: 'Administration' });
    await checkInitialListNavigation(page, `initial ${name} list`, resource, async () => {
      await navigation.getByRole('link', { name: 'Settings', exact: true }).click();
      await expect(page).toHaveURL('/settings');
      return navigation.getByRole('link', { name, exact: true });
    });
  });
}

const processingOrigins = [
  { path: '/media', link: 'Delete an individual artifact in Processing' },
  { path: '/analyses/source-analysis', link: 'Back to Processing' },
];

for (const { path, link } of processingOrigins) {
  test(`opening Processing via "${link}" meets the initial list read budgets`, async ({ page }) => {
    const analysis: ManagedAnalysis = {
      id: 'source-analysis',
      videoId: 'source-video',
      videoFileName: 'Source analysis.mkv',
      matchId: 'source-match',
      matchTitle: 'Source match',
      teamName: 'Source team',
      requestedByName: 'Coach',
      stage: 'completed',
      stageChangedAt: fixtureDate,
      createdAt: fixtureDate,
      artifacts: [],
    };
    await page.route(`**/api/management/v1/analyses/${analysis.id}`, (route) => route.fulfill({ json: analysis }));
    await checkInitialListNavigation(
      page,
      `initial Processing list via "${link}"`,
      'analyses',
      async () => {
        await page.goto(path);
        if (path === `/analyses/${analysis.id}`) {
          await expect(page.getByRole('heading', { name: analysis.videoFileName, exact: true })).toBeVisible();
        }
        return page.getByRole('main').getByRole('link', { name: link, exact: true });
      },
      {
        row: (sample) => ({
          ...analysis,
          id: `processing-list-${sample}`,
          videoFileName: `Processing list ${sample}.mkv`,
        }),
        empty: 'Nothing has been processed yet. Coaches request processing in the Client.',
      },
    );
  });
}

function jobFailureEmailLink() {
  const renderedLink = process.env[failedAnalysisLinkVariable];
  if (!renderedLink) throw new Error(`Provide the rendered job failure email link via ${failedAnalysisLinkVariable}.`);
  return new URL(renderedLink);
}

const analysisLoading = { selector: 'main [role="status"]', text: 'Loading the analysis…' };
const analysisUnavailable = {
  selector: 'main [role="alert"]',
  text: 'This analysis is no longer available. Check the link or look for it in Processing.',
};
const analysisLoadFailed = {
  selector: 'main:has(button[aria-disabled="false"]) [role="alert"]',
  text: 'The analysis could not be loaded. Check your connection and try again.',
};
const failedAnalysisFile = 'failed-analysis.mkv';
const failedAnalysisReason = { selector: 'main dd', text: 'The detection job failed.' };

async function observeDocumentNavigation(page: Page, link: URL, pending: Signal, results: Signal[][]) {
  await page.addInitScript(
    ({ href, pending, results }) => {
      if (location.href !== href) return;
      const shown = ({ selector, text }: Signal) =>
        Array.from(document.querySelectorAll(selector)).some((target) => {
          const content = target.textContent?.trim() ?? '';
          return (
            (typeof text === 'string' ? content === text : text.test(content)) &&
            target.getClientRects().length > 0 &&
            getComputedStyle(target).visibility === 'visible'
          );
        });
      const sample = () => {
        if (performance.getEntriesByName('navigation-pending').length === 0 && shown(pending)) {
          performance.mark('navigation-pending');
        }
        if (results.some((signals) => signals.every(shown))) {
          performance.mark('navigation-result');
        } else {
          requestAnimationFrame(sample);
        }
      };
      requestAnimationFrame(sample);
    },
    { href: link.href, pending, results },
  );
}

async function measureAnalysisLinkNavigation(page: Page, link: URL): Promise<Timing> {
  await page.goto(link.href);
  return readDocumentNavigationTiming(page);
}

async function readDocumentNavigationTiming(page: Page, fromLinkActivation = false): Promise<Timing> {
  await page.waitForFunction(() => performance.getEntriesByName('navigation-result').length > 0, null, {
    timeout: 5000,
  });
  return page.evaluate((fromLinkActivation) => {
    const activation = fromLinkActivation ? sessionStorage.getItem('timed-link-activation') : null;
    if (fromLinkActivation && activation === null) throw new Error('Link activation was not recorded.');
    const offset = activation === null ? 0 : performance.timeOrigin - Number(activation);
    const originPending = fromLinkActivation ? sessionStorage.getItem('timed-link-pending') : null;
    return {
      acknowledgement:
        activation === null
          ? (performance.getEntriesByName('navigation-pending')[0]?.startTime ?? Number.POSITIVE_INFINITY)
          : originPending === null
            ? Number.POSITIVE_INFINITY
            : Number(originPending) - Number(activation),
      result: offset + performance.getEntriesByName('navigation-result')[0].startTime,
    };
  }, fromLinkActivation);
}

test('opening the job failure email link meets the initial analysis read budgets', async ({ page }) => {
  const link = jobFailureEmailLink();
  const timings: Array<Timing & { action: string }> = [];

  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(administrator.email);
  await page.getByLabel('Password').fill(administrator.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Members', exact: true })).toBeVisible();

  await observeDocumentNavigation(page, link, analysisLoading, [
    [{ selector: 'main h2', text: failedAnalysisFile }, failedAnalysisReason],
    [analysisUnavailable],
    [analysisLoadFailed],
  ]);

  let status = 200;
  let reads = 0;
  await page.route(new URL(`/api/management/v1${link.pathname}`, link).href, async (route) => {
    reads++;
    await allowPendingPaint(page);
    return status === 200 ? route.continue() : route.fulfill({ status });
  });

  for (let sample = 0; sample < timingSamples; sample++) {
    for (status of [200, 404, 503]) {
      reads = 0;
      const timing = await measureAnalysisLinkNavigation(page, link);
      timings.push({ action: `initial analysis details: ${status}`, ...timing });
      const main = page.getByRole('main');
      if (status === 200) {
        await expect(main.getByRole('heading', { name: failedAnalysisFile })).toBeVisible();
      } else {
        await expect(main.getByRole('alert')).toHaveText(
          status === 404 ? analysisUnavailable.text : analysisLoadFailed.text,
        );
        if (status === 503) await expect(main.getByRole('button', { name: 'Try again' })).toBeEnabled();
      }
      expect(reads).toBe(1);
    }
  }
  expectWithinBudget(timings);
});

const timingAnalysis: ManagedAnalysis = {
  id: 'timed-analysis',
  videoId: 'video',
  videoFileName: 'Timed analysis.mkv',
  matchId: 'match',
  matchTitle: 'Timed match',
  teamName: 'Timed team',
  requestedByName: 'Coach',
  stage: 'completed',
  stageChangedAt: fixtureDate,
  createdAt: fixtureDate,
  artifacts: [],
};

const recoveryAnalysisPath = `/analyses/${timingAnalysis.id}`;

async function observeSignInAgainActivation(link: Locator) {
  await link.evaluate((element) => {
    sessionStorage.removeItem('timed-link-activation');
    sessionStorage.removeItem('timed-link-pending');
    element.addEventListener(
      'click',
      () => {
        sessionStorage.setItem('timed-link-activation', String(performance.timeOrigin + performance.now()));
        const scope = element.parentElement;
        if (!scope) throw new Error('The sign-in link has no feedback container.');
        const observer = new MutationObserver(() => {
          const pending = scope.querySelector('[role="status"]');
          if (
            pending?.textContent?.trim() === 'Checking session…' &&
            pending.getClientRects().length > 0 &&
            getComputedStyle(pending).visibility === 'visible'
          ) {
            sessionStorage.setItem('timed-link-pending', String(performance.timeOrigin + performance.now()));
            observer.disconnect();
          }
        });
        observer.observe(scope, { childList: true, subtree: true });
      },
      { capture: true, once: true },
    );
  });
}

for (const status of [401, 403, 503, 200]) {
  test(`sign in again measures the reload through the session result (${status})`, async ({ page }) => {
    const timings: Array<Timing & { action: string }> = [];
    const signInUrl = new URL('/sign-in', baseURL);
    const signInForm = page.getByRole('button', { name: 'Sign in', exact: true });
    const row = 'fresh-member@example.org';
    let sessionChecks = 0;
    let memberReads = 0;
    let earlyForm = false;
    const results: Record<number, Signal[]> = {
      401: [
        {
          selector:
            'main form:has(input[type="email"]:enabled):has(input[type="password"]:enabled) button[aria-disabled="false"]',
          text: 'Sign in',
        },
      ],
      403: [
        { selector: 'main h1', text: 'No permission' },
        { selector: 'main p', text: 'Ask one of the club’s administrators if you need access.' },
      ],
      503: [
        {
          selector: 'main [role="alert"]',
          text: 'We couldn’t check your session. Check your connection and try again.',
        },
        { selector: 'main button[aria-disabled="false"]', text: 'Try again' },
      ],
      200: [firstPageRow(row)],
    };
    await observeDocumentNavigation(page, signInUrl, { selector: 'main [role="status"]', text: 'Checking session…' }, [
      results[status],
    ]);
    await page.route('**/api/management/v1/me', async (route) => {
      const check = ++sessionChecks;
      if (check === 2) {
        await page.waitForFunction(() => performance.getEntriesByName('navigation-pending').length > 0, null, {
          timeout: 5000,
        });
        earlyForm = await signInForm.isVisible();
        if (status !== 200) {
          return route.fulfill({ status, json: { type: 'about:blank', title: 'Session check failed', status } });
        }
      }
      return route.fulfill({
        json: {
          id: 'timing-admin',
          displayName: 'Timing administrator',
          email: 'timing-admin@example.org',
          isAdministrator: true,
          notificationEmailsEnabled: true,
        } satisfies Me,
      });
    });
    await page.route('**/api/management/v1/members?*', async (route) => {
      if (++memberReads === 1) return route.fulfill({ status: 401 });
      await allowPendingPaint(page);
      return route.fulfill({ json: { items: [firstPageRows('fresh-member', row).members], nextCursor: null } });
    });

    for (let sample = 0; sample < timingSamples; sample++) {
      await page.goto('about:blank');
      sessionChecks = memberReads = 0;
      earlyForm = false;
      await page.goto('/members');
      const link = page.getByRole('link', { name: 'Sign in again' });
      await expect(link).toBeVisible();
      expect([sessionChecks, memberReads]).toEqual([1, 1]);
      await observeSignInAgainActivation(link);
      await Promise.all([page.waitForURL(signInUrl.href, { waitUntil: 'commit' }), link.click()]);
      timings.push({ action: `sign in again: ${status}`, ...(await readDocumentNavigationTiming(page, true)) });
      expect(earlyForm).toBe(false);
      await expect(page).toHaveURL(status === 200 || status === 403 ? '/members' : '/sign-in');
      expect([sessionChecks, memberReads]).toEqual([2, status === 200 ? 2 : 1]);
    }
    expectWithinBudget(timings);
  });
}

const recoveryDestinations = [
  ...navigationLists,
  { ...navigationLists[0], name: 'default Members landing', entry: '/sign-in' },
  { name: 'Analysis details', path: recoveryAnalysisPath },
  { name: 'Settings', path: '/settings' },
];

for (const destination of recoveryDestinations) {
  const { name, path } = destination;
  const list = 'resource' in destination ? destination.resource : undefined;
  const detail = path === recoveryAnalysisPath;
  const defaultLanding = 'entry' in destination;
  const entry = defaultLanding ? destination.entry : path;
  const resource = list ?? (detail ? path.slice(1) : undefined);
  const flows: ReadonlyArray<
    'initial check' | 'after sign-out' | 'after sign-in' | 'manual after sign-in' | 'ordinary sign-in'
  > = defaultLanding
    ? (['initial check'] as const)
    : path === '/settings'
      ? (['initial check', 'after sign-out', 'ordinary sign-in', 'after sign-in', 'manual after sign-in'] as const)
      : detail
        ? (['initial check', 'after sign-out', 'after sign-in', 'manual after sign-in'] as const)
        : (['initial check', 'after sign-out'] as const);
  const outcomes = list
    ? (['loaded', 'empty', 'unavailable'] as const)
    : detail
      ? (['loaded', 'not found', 'unavailable'] as const)
      : (['loaded'] as const);

  test(`session recovery to ${name} meets the restored view budgets`, async ({ page }) => {
    const main = page.getByRole('main');
    const retry = main.getByRole('button', { name: 'Try again', exact: true });
    const signIn = main.getByRole('button', { name: 'Sign in', exact: true });
    const sessionFailure = (duringSignOut: boolean): Signal => ({
      selector: 'main:has(button[aria-disabled="false"]) [role="alert"]',
      text: duringSignOut
        ? 'Sign-out could not be confirmed. Check your connection and retry the session check.'
        : 'We couldn’t check your session. Check your connection and try again.',
    });
    const preference = (enabled: boolean): Signal => ({
      selector: 'main form p',
      text: `Last confirmed preference: ${enabled ? 'On' : 'Off'}.`,
    });
    const signedIn = {
      id: 'timing-admin',
      displayName: 'Timing administrator',
      email: administrator.email,
      isAdministrator: true,
    };
    const timings = Object.fromEntries(flows.map((flow) => [flow, [] as Array<Timing & { action: string }>]));
    const unavailableTimings: Array<Timing & { action: string }> = [];
    let flow: (typeof flows)[number];
    let outcome: (typeof outcomes)[number];
    let rowId: string;
    let rowText: string;
    let recoveredPreference: boolean;
    let sessionChecks = 0;
    let reads = 0;
    let mutations: string[] = [];
    const expectedChecks = () => (flow === 'after sign-out' || flow === 'manual after sign-in' ? 3 : 2);

    await page.route('**/api/management/v1/auth/{sign-in,sign-out}', async (route) => {
      expect(route.request().method()).toBe('POST');
      mutations.push(new URL(route.request().url()).pathname.split('/').at(-1) ?? '');
      await allowPendingPaint(page);
      return route.fulfill({ status: flow === 'ordinary sign-in' ? 204 : 502 });
    });
    await page.route('**/api/management/v1/me', async (route) => {
      expect(route.request().method()).toBe('GET');
      const check = ++sessionChecks;
      expect(check).toBeLessThanOrEqual(expectedChecks());
      if (check === 1 && flow !== 'after sign-out') {
        return route.fulfill({ status: flow === 'initial check' ? 503 : 401 });
      }
      if (check > 1) await allowPendingPaint(page);
      if (check === 2 && expectedChecks() === 3) return route.fulfill({ status: 503 });
      return route.fulfill({
        json: { ...signedIn, notificationEmailsEnabled: check === 1 ? !recoveredPreference : recoveredPreference },
      });
    });
    if (resource !== undefined) {
      await page.route(
        (url) => url.pathname === `/api/management/v1/${resource}`,
        async (route) => {
          expect(route.request().method()).toBe('GET');
          expect(new URL(route.request().url()).searchParams.has('cursor')).toBe(false);
          const beforeSignOut = flow === 'after sign-out' && sessionChecks === 1;
          expect(sessionChecks).toBe(beforeSignOut ? 1 : expectedChecks());
          expect(++reads).toBe(beforeSignOut || flow !== 'after sign-out' ? 1 : 2);
          if (!beforeSignOut) await allowPendingPaint(page);
          const id = beforeSignOut ? 'previous-row' : rowId;
          const text = beforeSignOut ? 'Previous session data' : rowText;
          if (list) {
            if (!beforeSignOut && outcome === 'unavailable') return unavailableList(route);
            const items = beforeSignOut || outcome === 'loaded' ? [firstPageRows(id, text)[list]] : [];
            return route.fulfill({ json: { items, nextCursor: null } });
          }
          if (!beforeSignOut && outcome !== 'loaded') {
            return route.fulfill({ status: outcome === 'not found' ? 404 : 503 });
          }
          return route.fulfill({ json: { ...timingAnalysis, matchTitle: text } });
        },
      );
    }

    for (let sample = 0; sample < timingSamples; sample++) {
      for (flow of flows) {
        for (outcome of outcomes) {
          await page.goto('about:blank');
          rowId = `recovered-${sample}-${flows.indexOf(flow)}`;
          rowText = `${rowId}@example.org`;
          recoveredPreference = sample % 2 !== 0;
          sessionChecks = reads = 0;
          mutations = [];
          await page.goto(entry);
          const afterSignOut = flow === 'after sign-out';
          const immediate = flow === 'after sign-in' || flow === 'ordinary sign-in';
          const afterSignIn = immediate || flow === 'manual after sign-in';
          if (afterSignIn) {
            await expect(page).toHaveURL('/sign-in');
            await page.getByLabel('Email address').fill(administrator.email);
            await page.getByLabel('Password').fill(administrator.password);
            expect([sessionChecks, reads, mutations]).toEqual([1, 0, []]);
          }
          if (afterSignOut || flow === 'manual after sign-in') {
            if (afterSignOut) {
              const previous = list
                ? firstPageRow('Previous session data')
                : detail
                  ? { selector: 'main dd', text: 'Previous session data' }
                  : preference(!recoveredPreference);
              await expect(page.locator(previous.selector).filter({ hasText: previous.text })).toBeVisible();
              expect([sessionChecks, reads, mutations]).toEqual([1, resource ? 1 : 0, []]);
            }
            unavailableTimings.push({
              action: `${flow} on ${name}: session unavailable`,
              ...(await measure(
                afterSignOut ? page.getByRole('button', { name: 'Sign out', exact: true }) : signIn,
                sessionFailure(afterSignOut),
                { pendingControlText: afterSignOut ? 'Signing out…' : 'Signing in…', requirePending: true },
              )),
            });
          }
          const expectedMutations = afterSignOut ? ['sign-out'] : afterSignIn ? ['sign-in'] : [];
          if (!immediate) {
            await expect(main.getByRole('alert')).toHaveText(sessionFailure(afterSignOut).text);
            expect([sessionChecks, reads, mutations]).toEqual([
              expectedChecks() - 1,
              afterSignOut && resource ? 1 : 0,
              expectedMutations,
            ]);
          }

          const result = list
            ? outcome === 'loaded'
              ? firstPageRow(rowText)
              : outcome === 'empty'
                ? firstPageEmpty
                : firstPageFailure
            : detail
              ? outcome === 'loaded'
                ? { selector: 'main dd', text: rowText }
                : outcome === 'not found'
                  ? analysisUnavailable
                  : analysisLoadFailed
              : preference(recoveredPreference);
          timings[flow].push({
            action: `${flow} to ${name}: ${outcome}`,
            ...(await measure(immediate ? signIn : retry, result, {
              pendingControlText: immediate ? 'Signing in…' : 'Checking session…',
              requirePending: true,
              transition: list ? firstPagePending : detail ? analysisLoading : undefined,
            })),
          });
          await expect(page).toHaveURL(path);
          if (outcome === 'unavailable') {
            await expect(main.getByRole('alert')).toHaveText(list ? pagedReadFailure : analysisLoadFailed.text);
            await expect(retry).toBeEnabled();
          }
          if (!resource) {
            const checkbox = main.getByRole('checkbox', { name: 'Send me notification emails' });
            await expect(checkbox).toBeChecked({ checked: recoveredPreference });
          }
          expect([sessionChecks, reads, mutations]).toEqual([
            expectedChecks(),
            resource ? (afterSignOut ? 2 : 1) : 0,
            expectedMutations,
          ]);
        }
      }
    }
    for (const flow of flows) expectWithinBudget(timings[flow]);
    if (unavailableTimings.length > 0) expectWithinBudget(unavailableTimings);
  });
}

test('opening the job failure email link signed out and signing in meet separate read budgets', async ({ page }) => {
  const link = jobFailureEmailLink();
  const linkTimings: Array<Timing & { action: string }> = [];
  const signInTimings: typeof linkTimings = [];
  const signIn = page.getByRole('button', { name: 'Sign in', exact: true });
  const sessionUnavailable = {
    selector: 'main:has(button[aria-disabled="false"]) [role="alert"]',
    text: 'We couldn’t check your session. Check your connection and try again.',
  };
  const results = { 200: failedAnalysisReason, 404: analysisUnavailable, 503: analysisLoadFailed };
  let sessionStatus: 401 | 503 = 401;
  let status: keyof typeof results;
  let sessionReads = 0;
  let signIns = 0;
  let detailReads = 0;

  await observeDocumentNavigation(page, link, { selector: 'main p[aria-live="polite"]', text: 'Loading…' }, [
    [{ selector: 'main form:has(input[type="email"]):has(input[type="password"]) button', text: 'Sign in' }],
    [sessionUnavailable],
  ]);
  await page.route('**/api/management/v1/me', async (route) => {
    sessionReads++;
    if (signIns === 0) {
      await allowPendingPaint(page);
      return route.fulfill({ status: sessionStatus });
    }
    return route.fulfill({
      json: { id: 'timing-admin', displayName: 'Timing administrator', status: 'active', isAdministrator: true },
    });
  });
  await page.route('**/api/management/v1/auth/sign-in', async (route) => {
    expect(route.request().method()).toBe('POST');
    signIns++;
    await allowPendingPaint(page);
    return route.fulfill({ status: 204 });
  });
  await page.route(new URL(`/api/management/v1${link.pathname}`, link).href, async (route) => {
    expect(signIns).toBe(1);
    detailReads++;
    await allowPendingPaint(page);
    return status === 200
      ? route.fulfill({
          json: {
            ...timingAnalysis,
            id: link.pathname.split('/').at(-1),
            videoFileName: failedAnalysisFile,
            stage: 'failed',
            failureReason: failedAnalysisReason.text,
          },
        })
      : route.fulfill({ status });
  });

  for (let sample = 0; sample < timingSamples; sample++) {
    for (status of [200, 404, 503] as const) {
      await page.goto('about:blank');
      sessionStatus = 401;
      sessionReads = signIns = detailReads = 0;
      linkTimings.push({
        action: 'open signed-out email link: sign-in prompt',
        ...(await measureAnalysisLinkNavigation(page, link)),
      });
      await expect(page).toHaveURL(new URL('/sign-in', link).href);
      await expect(signIn).toBeEnabled();
      expect([sessionReads, signIns, detailReads]).toEqual([1, 0, 0]);

      await page.getByLabel('Email address').fill(administrator.email);
      await page.getByLabel('Password').fill(administrator.password);
      signInTimings.push({
        action: `sign in from email link: ${status}`,
        ...(await measure(signIn, results[status], {
          pendingControlText: 'Signing in…',
          requirePending: true,
          transition: analysisLoading,
        })),
      });
      await expect(page).toHaveURL(link.href);
      if (status === 200) await expect(page.getByRole('heading', { name: failedAnalysisFile })).toBeVisible();
      if (status === 503) await expect(page.getByRole('button', { name: 'Try again' })).toBeEnabled();
      expect([sessionReads, signIns, detailReads]).toEqual([2, 1, 1]);
    }

    await page.goto('about:blank');
    sessionStatus = 503;
    sessionReads = signIns = detailReads = 0;
    linkTimings.push({
      action: 'open signed-out email link: session unavailable',
      ...(await measureAnalysisLinkNavigation(page, link)),
    });
    await expect(page.getByRole('main').getByRole('alert')).toHaveText(sessionUnavailable.text);
    await expect(page.getByRole('button', { name: 'Try again' })).toBeEnabled();
    expect([sessionReads, signIns, detailReads]).toEqual([1, 0, 0]);
  }
  expectWithinBudget(linkTimings);
  expectWithinBudget(signInTimings);
});

test('analysis details retries meet the acknowledgement and completion budgets', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const analysis = timingAnalysis;
  let attempts = 0;
  let result = 200;
  await page.route('**/api/management/v1/me', (route) =>
    route.fulfill({ json: { id: 'admin', displayName: 'Admin', isAdministrator: true } }),
  );
  await page.route(`**/api/management/v1/analyses/${analysis.id}`, async (route) => {
    if (++attempts === 1) return route.fulfill({ status: 503 });
    await allowPendingPaint(page);
    return result === 200 ? route.fulfill({ json: analysis }) : route.fulfill({ status: result });
  });

  for (let sample = 0; sample < timingSamples; sample++) {
    for (result of [200, 404, 503]) {
      attempts = 0;
      await page.goto(`/analyses/${analysis.id}`);
      await expect(page.getByRole('main').getByRole('alert')).toHaveText(analysisLoadFailed.text);
      timings.push({
        action: `analysis details retry: ${result}`,
        ...(await measure(
          page.getByRole('button', { name: 'Try again' }),
          result === 200
            ? { selector: 'main [role="status"]', text: 'Analysis loaded.' }
            : result === 404
              ? analysisUnavailable
              : analysisLoadFailed,
          {
            pending: analysisLoading,
            requirePending: true,
            allowRepeatedResult: result === 503,
          },
        )),
      });
      expect(attempts).toBe(2);
    }
  }
  expectWithinBudget(timings);
});

test('manually retrying a failed live analysis refresh meets the read budgets', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const path = `/analyses/${timingAnalysis.id}`;
  const endpoint = new URL(`/api/management/v1${path}`, baseURL).href;
  const main = page.getByRole('main');
  const oldStage = main.getByText('Detecting', { exact: true });
  const retry = main.getByRole('button', { name: 'Try again', exact: true });
  const refreshFailed = {
    ...analysisLoadFailed,
    text: 'The analysis could not be refreshed. Check your connection and try again.',
  };
  const results = {
    200: { selector: 'main [role="status"]', text: 'Analysis updated.' },
    404: analysisUnavailable,
    503: refreshFailed,
  };
  let status: keyof typeof results;
  let reads = 0;

  await mockPagedReadSession(page);
  await page.route(endpoint, async (route) => {
    switch (++reads) {
      case 1:
        return route.fulfill({ json: { ...timingAnalysis, stage: 'detecting' } });
      case 2:
        return route.fulfill({ status: 503 });
      case 3:
        await allowPendingPaint(page);
        await expect(oldStage).toBeVisible();
        return status === 200 ? route.fulfill({ json: timingAnalysis }) : route.fulfill({ status });
      default:
        throw new Error('Unexpected additional analysis refresh');
    }
  });

  for (let sample = 0; sample < timingSamples; sample++) {
    for (status of [200, 404, 503] as const) {
      reads = 0;
      await page.goto(path);
      await expect(main.getByRole('alert')).toHaveText(refreshFailed.text);
      await expect(oldStage).toBeVisible();
      expect(reads).toBe(2);
      await retry.evaluate((button) =>
        button.addEventListener('click', () => performance.mark('manual-refresh'), { capture: true, once: true }),
      );
      timings.push({
        action: `retry failed live refresh: ${status}`,
        ...(await measure(retry, results[status], {
          pending: { selector: 'main [role="status"]', text: 'Refreshing the analysis…' },
          requirePending: true,
          allowRepeatedResult: status === 503,
        })),
      });
      if (status === 200) await expect(main.getByText('Completed', { exact: true })).toBeVisible();
      if (status === 404) await expect(oldStage).toHaveCount(0);
      if (status === 503) {
        await expect(oldStage).toBeVisible();
        await expect(retry).toBeEnabled();
      }
      expect(reads).toBe(3);
      // A manual retry can join a poll already in flight; that poll must not count as the timed read.
      const { clicked, requested } = await page.evaluate(
        (url) => ({
          clicked: performance.getEntriesByName('manual-refresh')[0]?.startTime,
          requested: performance.getEntriesByName(url, 'resource').at(2)?.startTime,
        }),
        endpoint,
      );
      expect(clicked).toBeDefined();
      expect(requested).toBeGreaterThanOrEqual(clicked ?? Number.POSITIVE_INFINITY);
    }
  }
  expectWithinBudget(timings);
});

test('unconfirmed reset-link requests and explicit resubmissions meet the feedback budgets', async ({ page }) => {
  const first: Array<Timing & { action: string }> = [];
  const retries: typeof first = [];
  const pending = { selector: 'main button[aria-busy="true"]', text: 'Requesting…' };
  const unconfirmed = {
    selector: '.notices [role="alert"]',
    text: 'We couldn’t confirm your reset link request. Check your inbox before requesting another link.',
  };
  const accepted = { selector: '[role="status"]', text: 'Reset link request accepted.' };
  const accountNeutral = page.getByText(
    'If an active account uses this address, a password reset email is queued. The link works for 1 hour.',
    { exact: true },
  );
  const submitted: string[] = [];
  const nextPaint = () =>
    page.evaluate(() => new Promise<void>((done) => requestAnimationFrame(() => requestAnimationFrame(() => done()))));
  await page.route('**/api/management/v1/auth/recovery', async (route) => {
    expect(route.request().method()).toBe('POST');
    submitted.push(route.request().postDataJSON().email);
    const status = submitted.length % 2 === 1 ? 504 : 202;
    await nextPaint();
    await route.fulfill({ status });
  });

  for (let sample = 0; sample < timingSamples; sample++) {
    const email = `recovery-timing-${sample}@e2e.example.org`;
    await page.goto('/recovery');
    await page.getByLabel('Email address').fill(email);
    first.push({
      action: 'unconfirmed reset-link request',
      ...(await measure(page.getByRole('button', { name: 'Send reset link' }), unconfirmed, {
        pending,
        requirePending: true,
      })),
    });
    await expect(accountNeutral).toBeHidden();
    await nextPaint();
    expect(submitted.slice(sample * 2)).toEqual([email]);

    retries.push({
      action: 'explicit reset-link resubmission',
      ...(await measure(page.getByRole('button', { name: 'Request another reset link' }), accepted, {
        pending,
        requirePending: true,
      })),
    });
    await expect(accountNeutral).toBeVisible();
    await expect(page.getByText(unconfirmed.text, { exact: true })).toBeHidden();
    await nextPaint();
    expect(submitted.slice(sample * 2)).toEqual([email, email]);
  }

  expectWithinBudget(first);
  expectWithinBudget(retries);
});

for (const scenario of [
  {
    action: 'Activate account',
    entry: '/invitations/timing-token',
    endpoint: '/auth/invitations/timing-token/activate',
    guidance: 'ask a club administrator for a new invitation.',
  },
  {
    action: 'Change password',
    entry: '/recovery/timing-token',
    endpoint: '/auth/recovery/timing-token',
    guidance: 'request a new password reset link.',
  },
]) {
  test(`initial unconfirmed ${scenario.action.toLowerCase()} meets the feedback budgets`, async ({ page }) => {
    const timings: Array<Timing & { action: string }> = [];
    const password = 'new club account password';
    let submissions = 0;
    await page.route('**/api/management/v1/me', (route) => route.fulfill({ status: 401 }));
    await page.route(`**/api/management/v1${scenario.endpoint}`, async (route) => {
      expect(route.request().method()).toBe('POST');
      expect(route.request().postDataJSON()).toEqual({ password });
      submissions++;
      await allowPendingPaint(page);
      await route.fulfill({ status: 502 });
    });
    for (let sample = 0; sample < timingSamples; sample++) {
      await page.goto(scenario.entry);
      await page.getByLabel('New password', { exact: true }).fill(password);
      await page.getByLabel('Repeat the new password').fill(password);
      timings.push({
        action: scenario.action,
        ...(await measure(
          page.getByRole('button', { name: scenario.action }),
          { selector: 'main p:has(a[href="/sign-in"])', text: /couldn’t confirm.*Try signing in/ },
          { requirePending: true, pendingControlText: 'Saving…' },
        )),
      });
      await expect(page.getByRole('link', { name: 'Try signing in' })).toHaveAttribute('href', '/sign-in');
      await expect(page.locator('main p').filter({ hasText: scenario.guidance })).toBeVisible();
      await expect(page.getByLabel('New password', { exact: true })).toHaveCount(0);
      await allowPendingPaint(page);
      expect(submissions).toBe(sample + 1);
    }
    expectWithinBudget(timings);
  });
}

test('management actions acknowledge within 100 ms and 95% finish within 1 s', async ({ browser }) => {
  const timings: Array<Timing & { action: string }> = [];
  const status = '[role="status"]';
  const stampOrigin = new URL(baseURL).origin;
  const accountLinks = JSON.parse(process.env[accountTimingLinksVariable] ?? '[]') as AccountTimingLinks[];
  for (let sample = 1; sample <= timingSamples; sample++) {
    const links = accountLinks[sample - 1];
    if (links === undefined) {
      throw new Error(`Provide invitation and recovery fixtures for every sample via ${accountTimingLinksVariable}.`);
    }
    for (const [path, rendered] of [
      ['invitations', links.invitation],
      ['recovery', links.recovery],
    ]) {
      const link = new URL(rendered);
      expect(link.origin).toBe(stampOrigin);
      expect(link.pathname).toMatch(new RegExp(`^/${path}/[^/]+$`));
      expect(link.search + link.hash).toBe('');
    }
    const page = await browser.newPage({ baseURL: test.info().project.use.baseURL, ignoreHTTPSErrors: true });
    await page.context().grantPermissions(['clipboard-write']);
    const suffix = randomUUID().slice(0, 8);
    const memberName = `Timing Member ${suffix}`;
    const email = `timing.${suffix}@e2e.example.org`;
    const teamName = `Timing Team ${suffix}`;
    const renamedTeam = `Renamed ${teamName}`;
    const managerName = `Timing Manager ${suffix}`;
    const record = async (
      action: string,
      control: Locator,
      selector: string,
      text: Signal['text'],
      options?: Parameters<typeof measure>[2],
    ) => {
      timings.push({ action, ...(await measure(control, { selector, text }, options)) });
    };
    const submit = (
      action: string,
      control: Locator,
      pendingControlText: string,
      selector: string,
      text: Signal['text'],
    ) => record(action, control, selector, text, { requirePending: true, pendingControlText });
    try {
      // Let Chromium render the pending label before forwarding a mutation to the real stamp.
      await page.route('**/api/management/v1/**', async (route) => {
        if (route.request().method() !== 'GET') await allowPendingPaint(page);
        await route.fallback();
      });
      await page.route(
        '**/api/management/v1/members?*',
        async (route) => {
          await allowPendingPaint(page);
          await route.fallback();
        },
        { times: 1 },
      );
      await page.goto('/sign-in');
      await page.getByLabel('Email address').fill(administrator.email);
      await page.getByLabel('Password').fill(administrator.password);
      timings.push({
        action: 'sign in and load the first Members page',
        ...(await measure(
          page.getByRole('button', { name: 'Sign in', exact: true }),
          firstPageRow(administrator.email),
          {
            pendingControlText: 'Signing in…',
            requirePending: true,
            transition: firstPagePending,
          },
        )),
      });

      await page.getByLabel('Email address').fill(email);
      await page.getByLabel('Name', { exact: true }).fill(memberName);
      await submit(
        'invite',
        page.getByRole('button', { name: 'Send invitation' }),
        'Queueing…',
        status,
        `Invitation email queued for ${email}.`,
      );

      await page.getByRole('link', { name: 'Teams' }).click();
      await page.getByLabel('Team name').fill(teamName);
      const createTeam = page.getByRole('button', { name: 'Create team' });
      await submit('create team', createTeam, 'Creating…', status, `${teamName} is created.`);
      await page.getByLabel('Team name').fill(teamName);
      await submit(
        'duplicate team',
        createTeam,
        'Creating…',
        '[role="alert"]',
        'An active team already has this name. Choose a different name.',
      );
      await page.getByRole('button', { name: `Edit coaches of ${teamName}` }).click();
      const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
      await coaches.getByLabel(coach.displayName).check();
      await submit(
        'assign coaches',
        coaches.getByRole('button', { name: 'Save coaches' }),
        'Saving…',
        status,
        `The coaches of ${teamName} are saved.`,
      );

      await page.getByRole('button', { name: `Rename ${teamName}` }).click();
      const rename = page.getByRole('dialog', { name: `Rename ${teamName}` });
      await rename.getByLabel('New team name').fill(renamedTeam);
      await submit(
        'rename team',
        rename.getByRole('button', { name: 'Save name' }),
        'Saving…',
        status,
        `The team is now called ${renamedTeam}.`,
      );

      await page.getByRole('link', { name: 'Members' }).click();
      await submit(
        'grant administrator access',
        page.getByRole('button', { name: `Grant administrator access for ${memberName}` }),
        'Saving…',
        status,
        `${memberName} now has administrator access.`,
      );
      await record(
        'open remove administrator access confirmation',
        page.getByRole('button', { name: `Remove administrator access for ${memberName}` }),
        'dialog[open] h2',
        'Remove administrator access',
      );
      const removeAdministrator = page.getByRole('dialog', { name: 'Remove administrator access' });
      await expect(removeAdministrator.getByRole('button', { name: 'Cancel' })).toBeFocused();
      await submit(
        'remove administrator access',
        removeAdministrator.getByRole('button', { name: 'Remove administrator access' }),
        'Saving…',
        status,
        `${memberName} no longer has administrator access.`,
      );
      await page.getByRole('button', { name: `Revoke access for ${memberName}` }).click();
      await submit(
        'revoke',
        page.getByRole('dialog').getByRole('button', { name: 'Revoke access' }),
        'Revoking…',
        status,
        `${memberName}’s access is revoked.`,
      );
      await submit(
        'reinvite',
        page.getByRole('button', { name: `Invite again ${memberName}` }),
        'Queueing…',
        status,
        `A new invitation email for ${memberName} is queued.`,
      );

      await page.getByRole('link', { name: 'Teams' }).click();
      await page.getByRole('button', { name: `Archive team ${renamedTeam}` }).click();
      await submit(
        'archive',
        page.getByRole('dialog').getByRole('button', { name: 'Archive team' }),
        'Archiving…',
        status,
        `${renamedTeam} is archived.`,
      );

      // Exercise the real keyset endpoint without needing more than the two seeded or created teams.
      const teamsApi = '**/api/management/v1/teams?*';
      const pageFailure = 'Could not load the next page. Try again.';
      let failNextPage = false;
      await page.route(teamsApi, async (route) => {
        const url = new URL(route.request().url());
        if (failNextPage && url.searchParams.has('cursor')) {
          failNextPage = false;
          await route.fulfill({ status: 503, json: { title: pageFailure } });
        } else {
          url.searchParams.set('limit', '1');
          await route.continue({ url: url.href });
        }
      });
      const more = page.getByRole('button', { name: 'Load more', exact: true });
      const pageLoaded = /^1 more item loaded\. 2 shown\.( No more items\.)?$/;
      await page.reload();
      await record('load a page', more, '.list-status', pageLoaded);
      await page.reload();
      failNextPage = true;
      await record('failed page load', more, '.table-wrap [role="alert"]', pageFailure);
      await record(
        'retry loading a page',
        page.getByRole('button', { name: 'Retry loading more' }),
        '.list-status',
        pageLoaded,
      );
      await page.unroute(teamsApi);

      await page.getByRole('link', { name: 'Staff Managers' }).click();
      await record(
        'open Staff Manager job history',
        page.getByRole('button', { name: 'Show jobs of Timing Fixture Manager' }),
        'dialog[open] td',
        'Rendering, attempt 1',
        { pending: { selector: 'dialog[open] .list-status', text: 'Loading…' } },
      );
      await page.getByRole('dialog').getByRole('button', { name: 'Close' }).click();
      await page.getByLabel(/^Name/).fill(managerName);
      await page.getByLabel(/^Contact email/).fill(`compute.${suffix}@e2e.example.org`);
      await submit(
        'register Staff Manager',
        page.getByRole('button', { name: 'Register Staff Manager' }),
        'Registering…',
        'dialog[open] h2',
        `Secret for ${managerName}`,
      );
      await submit(
        'copy Staff Manager secret',
        page.getByRole('button', { name: 'Copy secret' }),
        'Copying…',
        'dialog[open] [role="status"]',
        'Copied.',
      );
      await page.getByRole('button', { name: 'I have stored the secret' }).click();
      await page.getByRole('button', { name: `Revoke ${managerName}` }).click();
      await submit(
        'revoke Staff Manager',
        page.getByRole('dialog').getByRole('button', { name: 'Revoke Staff Manager', exact: true }),
        'Revoking…',
        status,
        `${managerName} lost access immediately. Open job attempts will be closed in the background. The revocation email is queued.`,
      );

      await page.getByRole('link', { name: 'Processing', exact: true }).click();
      const filter = page.getByLabel('Show', { exact: true });
      const pending = { selector: '.list-status', text: 'Loading…' };
      await record(
        'filter processing to waiting',
        filter,
        '.empty',
        'Nothing is in this stage. Choose Everything under Show to view all stages.',
        { value: 'waiting', pending },
      );
      await record('filter processing to completed', filter, 'tbody td', `timing-${sample}.mkv`, {
        value: 'completed',
        pending,
      });
      await page.getByRole('button', { name: `Delete overlay video of timing-${sample}.mkv` }).click();
      await submit(
        'delete artifact',
        page.getByRole('dialog').getByRole('button', { name: 'Delete artifact' }),
        'Deleting…',
        status,
        `Overlay video of timing-${sample}.mkv was removed from coach access. Storage cleanup is queued.`,
      );

      await page.getByRole('link', { name: 'Media' }).click();
      await page.getByRole('button', { name: `Delete video timing-${sample}.mkv of Timing Match` }).click();
      await submit(
        'delete video',
        page.getByRole('dialog').getByRole('button', { name: 'Delete video' }),
        'Deleting…',
        status,
        `timing-${sample}.mkv was removed from coach access. Storage cleanup is queued.`,
      );

      await page.getByRole('link', { name: 'Email deliveries' }).click();
      const retryEmail = `retry-${sample}@e2e.example.org`;
      await submit(
        'retry email',
        page.getByRole('button', { name: `Retry email to ${retryEmail}` }),
        'Retrying…',
        status,
        `The email to ${retryEmail} is queued again.`,
      );

      await page.getByRole('link', { name: 'Settings' }).click();
      const notifications = page.getByRole('checkbox', { name: 'Send me notification emails' });
      const enabled = !(await notifications.isChecked());
      await notifications.setChecked(enabled);
      await submit(
        'save settings',
        page.getByRole('button', { name: 'Save settings' }),
        'Saving…',
        status,
        enabled ? 'You will receive notification emails.' : 'You will no longer receive notification emails.',
      );

      await submit(
        'sign out',
        page.getByRole('button', { name: 'Sign out' }),
        'Signing out…',
        status,
        'You are signed out.',
      );
      await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();

      const newPassword = 'new club account password';
      const fillPassword = async () => {
        await page.getByLabel('New password', { exact: true }).fill(newPassword);
        await page.getByLabel('Repeat the new password').fill(newPassword);
      };
      await page.goto(links.invitation);
      await fillPassword();
      await submit(
        'activate invitation',
        page.getByRole('button', { name: 'Activate account' }),
        'Saving…',
        status,
        'Your account is active.',
      );

      await page.goto('/recovery');
      await page.getByLabel('Email address').fill(links.email);
      await submit(
        'request password reset',
        page.getByRole('button', { name: 'Send reset link' }),
        'Requesting…',
        status,
        'Reset link request accepted.',
      );

      await page.goto(links.recovery);
      await fillPassword();
      await submit(
        'reset password',
        page.getByRole('button', { name: 'Change password' }),
        'Saving…',
        status,
        'Your password is changed.',
      );
    } finally {
      await page.close();
    }
  }

  expectWithinBudget(timings);
});

function expectWithinBudget(timings: Array<Timing & { action: string }>) {
  for (const { action, acknowledgement } of timings) {
    expect.soft(acknowledgement, `${action} acknowledgement in milliseconds`).toBeLessThanOrEqual(100);
  }
  const fast = timings.filter(({ result }) => result <= 1000).length;
  expect(
    fast / timings.length,
    `Actions exceeding 1 s: ${JSON.stringify(timings.filter(({ result }) => result > 1000))}`,
  ).toBeGreaterThanOrEqual(0.95);
}

test('email delivery status filters acknowledge within 100 ms and 95% finish within 1 s', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const filter = page.getByLabel('Show', { exact: true });
  const table = page.locator('main .table-wrap');
  const pending = { selector: 'main .table-wrap .list-status', text: 'Loading…' };
  const failure = 'Email deliveries could not be loaded. Wait a moment and try again.';
  const failed = 'failed-filter@example.org';
  const sent = 'sent-filter@example.org';
  const delivery = {
    template: 'invitation',
    attemptCount: 1,
    createdAt: '2026-01-01T10:00:00Z',
  };
  const requested: Array<string | null> = [];
  await page.route('**/api/management/v1/me', (route) =>
    route.fulfill({
      json: { id: randomUUID(), displayName: 'Timing administrator', status: 'active', isAdministrator: true },
    }),
  );
  await page.route('**/api/management/v1/email-deliveries?*', async (route) => {
    const status = new URL(route.request().url()).searchParams.get('status');
    requested.push(status);
    await expect(page.locator(pending.selector)).toHaveText(pending.text);
    await page.evaluate(
      () => new Promise<void>((done) => requestAnimationFrame(() => requestAnimationFrame(() => done()))),
    );
    if (status === null) {
      return route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        json: {
          type: 'https://herberger.app/problems/dependency-unavailable',
          title: 'A required service is unavailable.',
          status: 503,
          detail: failure,
        },
      });
    }
    const items =
      status === 'queued'
        ? []
        : [{ ...delivery, status, id: randomUUID(), recipient: status === 'sent' ? sent : failed }];
    return route.fulfill({ json: { items, nextCursor: null } });
  });

  await page.goto('/email-deliveries');
  await expect(table.getByRole('cell', { name: failed, exact: true })).toBeVisible();
  expect(requested).toEqual(['failed']);
  const cases = [
    { value: 'sent', result: filterCompletion(pending.selector), recipient: sent },
    {
      value: 'queued',
      result: filterCompletion(pending.selector, true),
    },
    { value: '', result: { selector: 'main .table-wrap [role="alert"]', text: failure } },
    { value: 'failed', result: filterCompletion(pending.selector), recipient: failed },
  ];
  for (let sample = 0; sample < timingSamples; sample++) {
    for (const { value, result, recipient } of cases) {
      timings.push({
        action: `filter email deliveries to ${value || 'all'}`,
        ...(await measure(filter, result, {
          value,
          pending,
          transition: pending,
          requirePending: true,
          allowRepeatedResult: value === 'sent',
        })),
      });
      if (value === '') await expect(table.getByRole('button', { name: 'Try again' })).toBeVisible();
      else if (value === 'queued') {
        await expect(table.locator('.empty')).toHaveText(
          'No queued email deliveries. Choose All deliveries under Show to view other statuses.',
        );
      } else {
        await expect(table.getByRole('cell', { name: recipient, exact: true })).toBeVisible();
      }
    }
    expect(requested.slice(1 + sample * cases.length)).toEqual(['sent', 'queued', null, 'failed']);
  }
  expectWithinBudget(timings);
});

test('reconciliation checks and retries acknowledge within 100 ms and 95% finish within 1 s', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const initialTimings = new Map<string, typeof timings>();
  const retryTimings: typeof timings = [];
  const assignmentTimings: typeof timings = [];
  const archiveCheckTimings: typeof timings = [];
  const recoveredRegistrationTimings: typeof timings = [];
  const preferenceAcceptanceTimings: typeof timings = [];
  const preferenceSaveTimings: typeof timings = [];
  const status = '[role="status"]';
  const alert = '[role="alert"]';
  const prefix = '/api/management/v1';
  const lost = { status: 502 };
  const missing = { status: 404 };
  const unavailable = { status: 503 };
  const me = {
    id: 'admin',
    email: administrator.email,
    displayName: 'Admin',
    isAdministrator: true,
    notificationEmailsEnabled: true,
  };
  const member = {
    id: 'later-member',
    email: 'later@example.org',
    displayName: 'Later Member',
    status: 'active',
    isAdministrator: false,
    version: 1,
    invitedAt: '2026-01-01T10:00:00Z',
  };
  const team = { id: 'later-team', name: 'Later Team', archived: false, version: 1, coachAssignmentVersion: 1 };
  const manager = {
    id: 'later-manager',
    displayName: 'Later Manager',
    contactEmail: 'manager@example.org',
    status: 'active',
    registeredAt: '2026-01-01T10:00:00Z',
  };
  const list = (items: unknown[]) => ({ json: { items, nextCursor: null } });
  type Reply = { status?: number; json?: object };
  type ReplyFactory = (body: Record<string, string>) => Reply | Promise<Reply>;
  const replies = new Map<string, ReplyFactory>();
  const mock = (method: string, path: string, reply: Reply | ReplyFactory) => {
    replies.set(`${method} ${path}`, typeof reply === 'function' ? reply : () => reply);
  };
  const delayed = new Set<string>();
  const writes = new Map<string, number>();
  await page.route(`**${prefix}/**`, async (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname.slice(prefix.length);
    const method = request.method();
    const key = `${method} ${path}`;
    const reply = replies.get(key);
    if (reply === undefined) throw new Error(`Unexpected reconciliation fixture request: ${method} ${path}`);
    if (method !== 'GET') writes.set(key, (writes.get(key) ?? 0) + 1);
    if (delayed.has(key)) await allowPendingPaint(page);
    await route.fulfill(await reply(request.postDataJSON() as Record<string, string>));
  });

  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const initial = async (
    action: string,
    control: Locator,
    mutation: string,
    pendingControlText: string,
    result: Signal,
    transition?: Signal,
  ) => {
    const before = writes.get(mutation) ?? 0;
    delayed.add(mutation);
    try {
      const timing = await measure(control, result, { requirePending: true, pendingControlText, transition });
      const samples = initialTimings.get(action) ?? [];
      samples.push({ action, ...timing });
      initialTimings.set(action, samples);
      await allowPendingPaint(page);
      expect(writes.get(mutation), `${action} must not replay the mutation`).toBe(before + 1);
    } finally {
      delayed.delete(mutation);
    }
  };
  const check = async (
    action: string,
    control: Locator,
    path: string,
    reply: Reply | (() => Reply),
    result: Signal,
    samples = timings,
  ) => {
    mock('GET', path, reply);
    delayed.add(`GET ${path}`);
    try {
      samples.push({ action, ...(await measure(control, result, { requirePending: true })) });
    } finally {
      delayed.delete(`GET ${path}`);
    }
  };
  const checkCreation = async (
    collection: string,
    postPath: string,
    checkName: string,
    fill: () => Promise<void>,
    submit: { name: string; pending: string },
    record: object,
    failure: Signal['text'],
    result: Signal,
    retry: { name: string; checking: string; registration?: string },
  ) => {
    const idField = retry.registration === undefined ? 'creationId' : 'registrationId';
    let path = '';
    let original: Record<string, string>;
    const beginUnconfirmed = async () => {
      let checks = 0;
      mock('POST', postPath, (body) => {
        if (!body[idField]) throw new Error(`Missing ${idField} in ${postPath}`);
        original = body;
        path = `${collection}/${body[idField]}`;
        mock('GET', path, async () => {
          checks++;
          await allowPendingPaint(page);
          return missing;
        });
        return lost;
      });
      await fill();
      await initial(
        submit.name,
        button(submit.name),
        `POST ${postPath}`,
        submit.pending,
        { selector: alert, text: 'The submission was not found yet. Check again or retry the original submission.' },
        { selector: 'button[aria-busy="true"]', text: retry.checking },
      );
      expect(checks).toBe(1);
      await expect(button(checkName)).toBeEnabled();
      await expect(button(retry.name)).toBeEnabled();
    };
    const created = () => ({ ...record, id: path.split('/').at(-1) });
    await beginUnconfirmed();
    await check(`${checkName} unavailable`, button(checkName), path, unavailable, { selector: alert, text: failure });
    await check(checkName, button(checkName), path, { json: created() }, result);

    for (const lateCommit of [false, true]) {
      await page.reload();
      await beginUnconfirmed();
      mock('POST', postPath, (body) => {
        expect(body).toEqual(original);
        return lateCommit ? { status: 409 } : { status: 201, json: { ...created(), secret: 'mock-one-time-secret' } };
      });
      mock('GET', path, { json: created() });
      const retryResult =
        lateCommit || retry.registration === undefined
          ? result
          : { selector: 'dialog[open] h2', text: `Secret for ${retry.registration}` };
      delayed.add(`POST ${postPath}`);
      delayed.add(`GET ${path}`);
      try {
        retryTimings.push({
          action: `${retry.name}${lateCommit ? ' after late commit' : ''}`,
          ...(await measure(button(retry.name), retryResult, {
            requirePending: true,
            transition: lateCommit ? { selector: 'button[aria-busy="true"]', text: retry.checking } : undefined,
          })),
        });
      } finally {
        delayed.delete(`POST ${postPath}`);
        delayed.delete(`GET ${path}`);
      }
      if (retry.registration !== undefined && !lateCommit) {
        await button('I have stored the secret').click();
      }
    }
    return path;
  };

  for (let sample = 0; sample < timingSamples; sample++) {
    replies.clear();
    mock('GET', '/me', { json: me });
    mock('GET', '/members', list([member]));
    mock('GET', '/teams', list([team]));
    mock('GET', '/staff-managers', list([manager]));

    await page.goto('/members');
    const invited = { ...member, displayName: 'Timing Invitee', email: 'invitee@example.org', status: 'invited' };
    await checkCreation(
      '/members',
      '/members/invitations',
      'Check invitation',
      async () => {
        await page.getByLabel('Email address').fill(invited.email);
        await page.getByLabel('Name', { exact: true }).fill(invited.displayName);
      },
      { name: 'Send invitation', pending: 'Queueing…' },
      invited,
      /The check is unavailable.*try checking again/,
      { selector: status, text: `Invitation email queued for ${invited.email}.` },
      { name: 'Retry invitation', checking: 'Checking invitation…' },
    );

    const memberPath = `/members/${member.id}`;
    mock('PATCH', memberPath, lost);
    mock('GET', memberPath, unavailable);
    await initial(
      'Grant administrator access',
      button(`Grant administrator access for ${member.displayName}`),
      `PATCH ${memberPath}`,
      'Saving…',
      {
        selector: alert,
        text: `The change for ${member.displayName} could not be confirmed. Use Check current member to try again.`,
      },
    );
    await check(
      'Check current member',
      button(`Check current member: ${member.displayName}`),
      memberPath,
      { json: { ...member, isAdministrator: true, version: 2 } },
      { selector: status, text: `${member.displayName} now has administrator access.` },
    );
    for (const change of [
      {
        action: 'Remove administrator access',
        control: 'Remove administrator access',
        opener: `Remove administrator access for ${member.displayName}`,
        mutation: `PATCH ${memberPath}`,
        pending: 'Saving…',
        current: { ...member, version: 3 },
        result: `${member.displayName} no longer has administrator access.`,
      },
      {
        action: 'Revoke member access',
        control: 'Revoke access',
        opener: `Revoke access for ${member.displayName}`,
        mutation: `POST ${memberPath}/revoke`,
        pending: 'Revoking…',
        current: { ...member, version: 4, status: 'revoked' },
        result: `${member.displayName}’s access is revoked.`,
      },
      {
        action: 'Invite member again',
        control: `Invite again ${member.displayName}`,
        mutation: `POST ${memberPath}/reinvite`,
        pending: 'Queueing…',
        current: { ...member, version: 5, status: 'invited' },
        result: `A new invitation email for ${member.displayName} is queued.`,
      },
    ]) {
      const [method, path] = change.mutation.split(' ');
      mock(method, path, lost);
      mock('GET', memberPath, { json: change.current });
      let control = button(change.control);
      if (change.opener !== undefined) {
        await button(change.opener).click();
        control = page.getByRole('dialog', { name: change.control }).getByRole('button', { name: change.control });
      }
      await initial(change.action, control, change.mutation, change.pending, {
        selector: status,
        text: change.result,
      });
    }

    await page.goto('/teams');
    const createdTeam = { ...team, name: 'New timing team' };
    await checkCreation(
      '/teams',
      '/teams',
      'Check team',
      async () => {
        await page.getByLabel('Team name').fill(createdTeam.name);
      },
      { name: 'Create team', pending: 'Creating…' },
      createdTeam,
      /The check is unavailable.*try checking again/,
      { selector: status, text: `${createdTeam.name} is created.` },
      { name: 'Retry team creation', checking: 'Checking team…' },
    );

    const teamPath = `/teams/${team.id}`;
    const assignmentsPath = `${teamPath}/coaches`;
    for (const changesDuringRetry of [false, true]) {
      let current = team;
      mock('GET', teamPath, () => ({ json: current }));
      mock('GET', assignmentsPath, unavailable);
      await button(`Edit coaches of ${team.name}`).click();
      const editor = page.getByRole('dialog', { name: `Coaches of ${team.name}` });
      await expect(editor.getByRole('alert')).toHaveText(
        'The assigned coaches could not be loaded. Try again before editing them.',
      );
      mock('GET', assignmentsPath, () => {
        if (changesDuringRetry) current = { ...team, version: team.version + 1 };
        return list([{ memberId: member.id, displayName: member.displayName }]);
      });
      const result = changesDuringRetry
        ? {
            selector: 'dialog[open] [role="alert"]',
            text: 'The team changed while assignments were loading. Retry assignments to load the current roster.',
          }
        : { selector: 'dialog[open] input:checked + label', text: member.displayName };
      delayed.add(`GET ${assignmentsPath}`);
      try {
        assignmentTimings.push({
          action: changesDuringRetry ? 'Retry assignments with a changed roster' : 'Retry assignments successfully',
          ...(await measure(editor.getByRole('button', { name: 'Retry assignments' }), result, {
            pending: { selector: 'dialog[open] [role="status"]', text: 'Loading assigned coaches…' },
            requirePending: true,
          })),
        });
      } finally {
        delayed.delete(`GET ${assignmentsPath}`);
      }
      await editor.getByRole('button', { name: 'Cancel' }).click();
    }
    mock('GET', teamPath, { json: team });
    mock('GET', assignmentsPath, list([]));
    await button(`Edit coaches of ${team.name}`).click();
    await page.getByRole('dialog').getByRole('checkbox', { name: member.displayName }).check();
    mock('PUT', assignmentsPath, (body) => {
      expect(body).toEqual({ memberIds: [member.id] });
      mock('GET', assignmentsPath, list([{ memberId: member.id, displayName: member.displayName }]));
      mock('GET', teamPath, { json: { ...team, version: 2, coachAssignmentVersion: 2 } });
      return lost;
    });
    await initial('Save coaches', button('Save coaches'), `PUT ${assignmentsPath}`, 'Saving…', {
      selector: status,
      text: `The coaches of ${team.name} are saved.`,
    });
    await expect(page.getByRole('dialog')).toHaveCount(0);
    mock('PATCH', teamPath, lost);
    mock('GET', teamPath, { json: { ...team, name: 'Renamed Team', version: 3 } });
    await button(`Rename ${team.name}`).click();
    await page.getByLabel('New team name').fill('Renamed Team');
    await initial('Save team name', button('Save name'), `PATCH ${teamPath}`, 'Saving…', {
      selector: status,
      text: 'The team is now called Renamed Team.',
    });
    await expect(page.getByRole('dialog')).toHaveCount(0);
    mock('POST', `${teamPath}/archive`, lost);
    mock('GET', teamPath, { json: { ...team, name: 'Renamed Team', archived: true, version: 4 } });
    await button('Archive team Renamed Team').click();
    await initial('Archive team', button('Archive team'), `POST ${teamPath}/archive`, 'Archiving…', {
      selector: status,
      text: 'Renamed Team is archived.',
    });
    await page.reload();
    mock('PATCH', teamPath, { status: 409, json: { title: 'Someone else changed this team.' } });
    await button(`Rename ${team.name}`).click();
    await page.getByLabel('New team name').fill('Draft name');
    await button('Save name').click();
    const checkTeam = button('Check current team');
    await check('Check edited team unavailable', checkTeam, teamPath, unavailable, {
      selector: 'dialog[open] .field-error',
      text: 'The current team could not be checked. Try checking again before saving.',
    });
    await check(
      'Check edited team',
      checkTeam,
      teamPath,
      { json: { ...team, name: 'Checked Team', version: 2 } },
      {
        selector: 'dialog[open] [role="status"]',
        text: /Current team name: Checked Team.*Review them before saving again/,
      },
    );
    await button('Cancel').click();

    for (const isMissing of [true, false]) {
      const current = isMissing
        ? { ...team, id: 'missing-archive-team', name: 'Missing Team' }
        : { ...team, id: 'retry-archive-team', name: 'Retry Team' };
      const currentPath = `/teams/${current.id}`;
      const archivePath = `${currentPath}/archive`;
      const archiveMutation = `POST ${archivePath}`;
      const archivePostsBefore = writes.get(archiveMutation) ?? 0;
      let exactReads = 0;
      mock('GET', '/teams', list([current]));
      mock('POST', archivePath, { status: 409 });
      mock('GET', currentPath, () => {
        exactReads++;
        return isMissing ? missing : unavailable;
      });
      await page.reload();
      const row = page.getByRole('row').filter({ has: page.getByRole('cell', { name: current.name, exact: true }) });
      await expect(row.getByRole('cell', { name: 'Active', exact: true })).toBeVisible();
      await row.getByRole('button', { name: `Archive team ${current.name}` }).click();
      const dialog = page.getByRole('dialog', { name: 'Archive team' });

      delayed.add(`GET ${currentPath}`);
      try {
        await initial(
          isMissing ? 'Archive stale team: exact read finds no team' : 'Archive stale team: exact read unavailable',
          dialog.getByRole('button', { name: 'Archive team' }),
          archiveMutation,
          'Archiving…',
          isMissing
            ? {
                selector: 'body:has(main .table-wrap .empty) dialog[open] [aria-live="assertive"] .field-error',
                text: 'This team could not be found. Close this dialog to return to the list.',
              }
            : {
                selector: 'dialog[open] [role="alert"]',
                text: 'The current team could not be checked. Use Check current team to try again.',
              },
          { selector: 'dialog[open] button[aria-busy="true"]', text: 'Checking team…' },
        );
      } finally {
        delayed.delete(`GET ${currentPath}`);
      }
      expect(exactReads).toBe(1);

      if (isMissing) {
        await expect(dialog.getByRole('button')).toHaveText(['Close']);
        await dialog.getByRole('button', { name: 'Close' }).click();
        await expect(row).toHaveCount(0);
      } else {
        const retryCheck = dialog.getByRole('button', { name: 'Check current team' });
        await expect(retryCheck).toBeEnabled();
        await check(
          'Check current team after an unavailable archive read',
          retryCheck,
          currentPath,
          () => {
            exactReads++;
            return { json: { ...current, archived: true, version: 2 } };
          },
          { selector: status, text: `${current.name} is archived.` },
          archiveCheckTimings,
        );
        await expect(row.getByRole('cell', { name: 'Archived', exact: true })).toBeVisible();
        expect(exactReads).toBe(2);
      }
      await expect(dialog).toHaveCount(0);
      expect(writes.get(archiveMutation), `${current.name} must not replay the archive`).toBe(archivePostsBefore + 1);
    }

    await page.goto('/staff-managers');
    const registered = { ...manager, displayName: 'Timing Registration', contactEmail: 'new-manager@example.org' };
    const recoveredPath = await checkCreation(
      '/staff-managers',
      '/staff-managers',
      'Check new registration',
      async () => {
        await page.getByLabel(/^Name/).fill(registered.displayName);
        await page.getByLabel(/^Contact email/).fill(registered.contactEmail);
      },
      { name: 'Register Staff Manager', pending: 'Registering…' },
      registered,
      /Registration could not be confirmed.*Use Check new registration/,
      {
        selector: alert,
        text: /Timing Registration was registered.*Use Revoke recovered registration/,
      },
      { name: 'Retry registration', checking: 'Checking registration…', registration: registered.displayName },
    );
    const recovered = { ...registered, id: recoveredPath.split('/').at(-1) };
    let recoveredRevocations = 0;
    let recoveredChecks = 0;
    mock('POST', `${recoveredPath}/revoke`, () => {
      recoveredRevocations++;
      return lost;
    });
    mock('GET', recoveredPath, () => {
      recoveredChecks++;
      return unavailable;
    });
    await button('Revoke recovered registration').click();
    delayed.add(`POST ${recoveredPath}/revoke`);
    try {
      recoveredRegistrationTimings.push({
        action: 'Revoke recovered registration',
        ...(await measure(
          page.getByRole('dialog').getByRole('button', { name: 'Revoke Staff Manager', exact: true }),
          {
            selector: alert,
            text: 'Revocation of Timing Registration could not be confirmed. Use Check registration to try again. Do not repeat the revocation until its status is known.',
          },
          { requirePending: true, pendingControlText: 'Revoking…' },
        )),
      });
    } finally {
      delayed.delete(`POST ${recoveredPath}/revoke`);
    }

    // The list-row confirmation clears the previous notice so the recovered check must produce fresh feedback.
    const managerPath = `/staff-managers/${manager.id}`;
    mock('POST', `${managerPath}/revoke`, lost);
    mock('GET', managerPath, unavailable);
    await button(`Revoke ${manager.displayName}`).click();
    await initial(
      'Revoke list-row Staff Manager',
      page.getByRole('dialog').getByRole('button', { name: 'Revoke Staff Manager', exact: true }),
      `POST ${managerPath}/revoke`,
      'Revoking…',
      {
        selector: alert,
        text: `Revocation of ${manager.displayName} could not be confirmed. Use Check registration to try again. Do not repeat the revocation until its status is known.`,
      },
    );
    await check(
      'Check revoked registration',
      button(`Check registration: ${manager.displayName}`),
      managerPath,
      { json: { ...manager, status: 'revoked', revokedAt: '2026-01-01T10:00:00Z', settlementStatus: 'completed' } },
      { selector: status, text: /^Later Manager lost access immediately\./ },
    );
    const checkRecovered = button('Check recovered registration');
    await check(
      'Check recovered registration unavailable',
      checkRecovered,
      recoveredPath,
      () => {
        recoveredChecks++;
        return unavailable;
      },
      { selector: alert, text: /^Revocation of Timing Registration could not be confirmed\./ },
      recoveredRegistrationTimings,
    );
    await check(
      'Check recovered registration confirmed',
      checkRecovered,
      recoveredPath,
      () => {
        recoveredChecks++;
        return {
          json: { ...recovered, status: 'revoked', revokedAt: recovered.registeredAt, settlementStatus: 'completed' },
        };
      },
      { selector: status, text: /^Timing Registration lost access immediately\./ },
      recoveredRegistrationTimings,
    );
    await expect(checkRecovered).toHaveCount(0);
    expect(recoveredChecks).toBe(3);
    expect(recoveredRevocations).toBe(1);

    await page.goto('/settings');
    mock('PATCH', '/me/notification-settings', lost);
    await page.getByRole('checkbox', { name: 'Send me notification emails' }).uncheck();
    await initial('Save settings', button('Save settings'), 'PATCH /me/notification-settings', 'Saving…', {
      selector: alert,
      text: 'The saved preference does not match your submission. Check again or use the checked preference as the starting point for another save.',
    });
    const preference = button('Check saved preference');
    await check('Check saved preference unavailable', preference, '/me', unavailable, {
      selector: alert,
      text: /The saved preference could not be checked.*try again/,
    });
    await check(
      'Check saved preference',
      preference,
      '/me',
      { json: { ...me, notificationEmailsEnabled: false } },
      { selector: status, text: 'You will no longer receive notification emails.' },
    );

    let preferencePatches = 0;
    mock('PATCH', '/me/notification-settings', (body) => {
      expect(body).toEqual({ enabled: true });
      preferencePatches++;
      return lost;
    });
    const draft = page.getByRole('checkbox', { name: 'Send me notification emails' });
    const save = button('Save settings');
    await draft.check();
    await save.click();
    await expect(page.getByRole('alert')).toContainText('The saved preference does not match your submission.');
    await expect(save).toBeDisabled();
    const accept = button('Use checked preference (Off)');
    preferenceAcceptanceTimings.push({
      action: 'Use checked preference',
      // A local action acknowledges with its final notice rather than a visible pending state.
      ...(await measure(accept, {
        selector: status,
        text: 'Using the checked preference as the starting point. Your draft is unchanged.',
      })),
    });
    await expect(accept).toHaveCount(0);
    await expect(preference).toHaveCount(0);
    await expect(save).toBeEnabled();
    await expect(draft).toBeChecked();
    await expect(page.getByText('Last confirmed preference: Off.')).toBeVisible();
    expect(preferencePatches).toBe(1);

    const preferencePath = '/me/notification-settings';
    const saveError = 'Settings could not be saved. Try again.';
    delayed.add(`PATCH ${preferencePath}`);
    try {
      for (const successful of [true, false]) {
        mock('PATCH', preferencePath, (body) => {
          expect(body).toEqual({ enabled: true });
          return successful
            ? { json: { ...me, notificationEmailsEnabled: true } }
            : { status: 400, json: { title: saveError } };
        });
        const result = successful
          ? { selector: status, text: 'You will receive notification emails.' }
          : { selector: alert, text: saveError };
        for (const repeated of [false, true]) {
          preferenceSaveTimings.push({
            action: `${repeated ? 'Repeat' : 'First'} Settings save (${successful ? 'success' : 'error'})`,
            ...(await measure(save, result, { requirePending: true, allowRepeatedResult: repeated })),
          });
          await expect(page.locator(result.selector)).toHaveText(result.text);
        }
      }
    } finally {
      delayed.delete(`PATCH ${preferencePath}`);
    }
  }
  expectWithinBudget(timings);
  expectWithinBudget(retryTimings);
  expectWithinBudget(assignmentTimings);
  expectWithinBudget(archiveCheckTimings);
  expectWithinBudget(recoveredRegistrationTimings);
  expectWithinBudget(preferenceAcceptanceTimings);
  expectWithinBudget(preferenceSaveTimings);
  for (const samples of initialTimings.values()) expectWithinBudget(samples);
});

test('background resubmissions acknowledge within 100 ms and 95% finish within 1 s', async ({ page }) => {
  const timings: Array<Timing & { action: string }> = [];
  const initialTimings: typeof timings = [];
  const prefix = '/api/management/v1';
  const progress = 'section[aria-label="Background operations"] li > p';
  const createdAt = '2026-01-01T10:00:00Z';
  const video = {
    id: randomUUID(),
    matchId: randomUUID(),
    matchTitle: 'Timing match',
    teamName: 'Timing team',
    originalFileName: 'timing.mkv',
    inspectionState: 'accepted',
    sizeBytes: 100,
    createdAt,
    version: 1,
  };
  const artifact = { id: randomUUID(), kind: 'overlay-video', sizeBytes: 100, createdAt, version: 1 };
  const analysis = {
    id: randomUUID(),
    videoId: video.id,
    videoFileName: video.originalFileName,
    matchId: video.matchId,
    matchTitle: video.matchTitle,
    teamName: video.teamName,
    requestedByName: 'Timing coach',
    stage: 'completed',
    stageChangedAt: createdAt,
    createdAt,
    artifacts: [artifact],
  };
  const delivery = {
    id: randomUUID(),
    recipient: 'timing-retry@example.org',
    template: 'invitation',
    status: 'failed',
    attemptCount: 3,
    createdAt,
  };
  const cases = [
    {
      action: 'video deletion',
      page: '/media',
      list: '/videos',
      items: [video],
      mutation: `/videos/${video.id}`,
      opener: `Delete video ${video.originalFileName} of ${video.matchTitle}`,
      retry: `Retry deletion ${video.originalFileName} of ${video.matchTitle}`,
      confirm: 'Delete video',
      label: video.originalFileName,
      rejection: 404,
    },
    {
      action: 'artifact deletion',
      page: '/analyses',
      list: '/analyses',
      items: [analysis],
      mutation: `/artifacts/${artifact.id}`,
      opener: `Delete overlay video of ${video.originalFileName}`,
      retry: `Retry deletion overlay video of ${video.originalFileName}`,
      confirm: 'Delete artifact',
      label: `Overlay video of ${video.originalFileName}`,
      rejection: 412,
    },
    {
      action: 'email retry',
      page: '/email-deliveries',
      list: '/email-deliveries',
      items: [delivery],
      mutation: `/email-deliveries/${delivery.id}/retry`,
      opener: `Retry email to ${delivery.recipient}`,
      retry: `Retry submission email to ${delivery.recipient}`,
      confirm: null,
      label: delivery.recipient,
      rejection: 409,
    },
  ];
  const nextPaint = () =>
    page.evaluate(() => new Promise<void>((done) => requestAnimationFrame(() => requestAnimationFrame(() => done()))));
  const apiPattern = `**${prefix}/**`;
  await page.clock.install();
  for (let sample = 0; sample < timingSamples; sample++) {
    for (const scenario of cases) {
      for (const lateCommit of [false, true]) {
        const email = scenario.confirm === null;
        const opener = page.getByRole('button', { name: scenario.opener, exact: true });
        const retry = page.getByRole('button', { name: scenario.retry, exact: true });
        const submission =
          scenario.confirm === null
            ? opener
            : page.getByRole('dialog', { name: scenario.confirm }).getByRole('button', { name: scenario.confirm });
        const checking = `${scenario.label}: Checking the original receipt and the current item.`;
        let operationId: string | null = null;
        let submissions = 0;
        let receiptMisses = 0;
        let reconciled = 0;
        let committed = false;
        await page.route(apiPattern, async (route) => {
          const request = route.request();
          const url = new URL(request.url());
          const path = url.pathname.slice(prefix.length);
          const receipt = email
            ? `/email-deliveries/${delivery.id}/retries/${operationId}`
            : `/media-deletions/${operationId}`;
          const cleanup = { id: operationId, status: 'completed', totalObjects: 1, remainingObjects: 0 };
          if (path === '/me') {
            return route.fulfill({
              json: { id: 'timing-admin', displayName: 'Timing administrator', isAdministrator: true },
            });
          }
          if (path === scenario.list) {
            return route.fulfill({ json: { items: committed ? [] : scenario.items, nextCursor: null } });
          }
          if (path === scenario.mutation && request.method() === (email ? 'POST' : 'DELETE')) {
            const id = url.searchParams.get('operationId');
            expect(id).toBeTruthy();
            if (++submissions === 1) {
              operationId = id;
              await nextPaint();
              return route.fulfill({ status: 502 });
            }
            expect(submissions).toBe(2);
            expect(id).toBe(operationId);
            expect(receiptMisses).toBeGreaterThanOrEqual(1);
            await nextPaint();
            committed = true;
            if (lateCommit) return route.fulfill({ status: scenario.rejection });
            return email ? route.fulfill({ status: 202 }) : route.fulfill({ status: 202, json: cleanup });
          }
          if (path === receipt) {
            if (!committed) {
              receiptMisses++;
              return route.fulfill({ status: 404 });
            }
            if (lateCommit) {
              await expect(page.locator(progress)).toHaveText(checking);
              await nextPaint();
              reconciled++;
            }
            return route.fulfill({ json: email ? { status: 'sent' } : cleanup });
          }
          throw new Error(`Unexpected background resubmission request: ${request.method()} ${path}`);
        });

        await page.goto(scenario.page);
        if (!email) await opener.click();
        initialTimings.push({
          action: `initial unconfirmed ${scenario.action}`,
          ...(await measure(
            submission,
            {
              selector: '.notices [role="alert"]',
              text: 'The Platform did not confirm the request. Check Background operations before trying again.',
            },
            {
              requirePending: true,
              pendingControlText: email ? 'Retrying…' : 'Deleting…',
              transition: {
                selector: progress,
                text: `${scenario.label}: Checking whether the Platform accepted the request.`,
              },
            },
          )),
        });
        await expect(page.locator(progress)).toHaveText(
          `${scenario.label}: Checking whether the Platform accepted the request.`,
        );
        // A failed deletion reloads the list; let that bounded read settle before skipping past its deadline.
        if (!email) await expect(opener).toBeVisible();
        // Advance only the initial receipt poll; the timed resubmission runs at normal speed.
        await page.clock.fastForward(5000);
        await expect(retry).toHaveText(email ? 'Retry submission' : 'Retry deletion');
        expect(submissions).toBe(1);
        if (!email) await retry.click();

        const result = {
          selector: progress,
          text: email
            ? `Email to ${scenario.label}: ${lateCommit ? 'Sent.' : 'Queued for delivery.'}`
            : `${scenario.label}: Storage cleanup complete.`,
        };
        timings.push({
          action: `${scenario.action}${lateCommit ? ' after late commit' : ''}`,
          ...(await measure(email ? retry : submission, result, {
            requirePending: true,
            transition: lateCommit ? { selector: progress, text: checking } : undefined,
          })),
        });
        expect(submissions).toBe(2);
        expect(reconciled).toBe(lateCommit ? 1 : 0);
        await page.evaluate(() => sessionStorage.removeItem('herberger.management.operations.timing-admin'));
        await page.goto('about:blank');
        await page.unroute(apiPattern);
      }
    }
  }
  for (const { action } of cases) {
    expectWithinBudget(initialTimings.filter((timing) => timing.action === `initial unconfirmed ${action}`));
  }
  expectWithinBudget(timings);
});
