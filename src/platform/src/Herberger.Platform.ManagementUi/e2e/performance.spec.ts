import { expect, test, type Locator, type Page } from '@playwright/test';
import { deferred } from '../src/test/deferred';
import { administrator, coach } from './environment';

type Timing = { acknowledgement: number | null; result: number };
type Signal = { selector: string; text?: string };
const busy = { selector: '[aria-busy="true"], [data-operation-state="pending"]' };

function installTiming({
  event,
  target,
  pending,
  result,
}: {
  event: 'click' | 'change' | 'entry';
  target?: string;
  pending: Signal;
  result: Signal;
}) {
  const visible = (signal: Signal) =>
    Array.from(document.querySelectorAll(signal.selector)).some(
      (element) =>
        element.getClientRects().length > 0 &&
        (signal.text === undefined || element.textContent?.includes(signal.text)),
    );
  const originalResult = event !== 'entry' && visible(result);
  let start: number | undefined = event === 'entry' ? 0 : undefined;
  let acknowledgement: number | null = null;
  const observer = new MutationObserver(() => {
    if (start === undefined) {
      return;
    }
    if (acknowledgement === null && visible(pending)) {
      acknowledgement = performance.now() - start;
    }
    if (!originalResult && visible(result)) {
      document.documentElement.dataset.operationTiming = JSON.stringify({
        acknowledgement,
        result: performance.now() - start,
      });
      observer.disconnect();
    }
  });
  delete document.documentElement?.dataset.operationTiming;
  observer.observe(document, { childList: true, subtree: true, attributes: true, characterData: true });
  if (event !== 'entry') {
    document.addEventListener(
      event,
      (e) => {
        if (
          start === undefined &&
          e.target instanceof Element &&
          target !== undefined &&
          e.target.closest(target) !== null
        ) {
          start = performance.now();
        }
      },
      { capture: true },
    );
  }
}

async function timing(page: Page): Promise<Timing> {
  await expect(page.locator('html')).toHaveAttribute('data-operation-timing', /"result":/, { timeout: 5000 });
  const measured = await page.locator('html').getAttribute('data-operation-timing');
  if (measured === null) {
    throw new Error('The timing result disappeared.');
  }
  return JSON.parse(measured) as Timing;
}

async function measure(page: Page, control: Locator, result: Signal, value?: string): Promise<Timing> {
  await control.evaluate((element) => element.setAttribute('data-timing-target', 'active'));
  const input = {
    event: value === undefined ? 'click' : 'change',
    target: '[data-timing-target="active"]',
    pending: busy,
    result,
  } as const;
  await page.evaluate(installTiming, input);
  if (value === undefined) {
    await control.click();
  } else {
    await control.selectOption(value);
  }
  const measured = await timing(page);
  await page.locator(input.target).evaluateAll((elements) => {
    elements.forEach((element) => element.removeAttribute('data-timing-target'));
  });
  return measured;
}

test('club administration acknowledges in 100 ms and completes p95 in one second', async ({ page }) => {
  const measurements = new Map<string, Timing>();
  const notice = (text: string): Signal => ({ selector: '[role="status"]', text });

  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(administrator.email);
  await page.getByLabel('Password').fill(administrator.password);
  measurements.set(
    'sign in',
    await measure(page, page.getByRole('button', { name: 'Sign in' }), { selector: 'h1', text: 'Members' }),
  );

  await page.addInitScript(installTiming, {
    event: 'entry' as const,
    pending: { selector: 'main', text: 'Checking your session' },
    result: { selector: 'h1', text: 'Teams' },
  });
  await page.goto('/teams');
  measurements.set('session check', await timing(page));

  const token = (await page.context().cookies()).find(({ name }) => name === 'XSRF-TOKEN');
  if (token === undefined) {
    throw new Error('Missing antiforgery cookie for the timing fixture.');
  }
  const headers = { 'X-XSRF-TOKEN': token.value };
  for (let start = 0; start < 52; start += 8) {
    const batch = Array.from({ length: Math.min(8, 52 - start) }, (_, index) =>
      page.request.post('/api/management/v1/teams', { data: { name: `Timing Team ${start + index}` }, headers }),
    );
    for (const response of await Promise.all(batch)) {
      expect(response.status()).toBe(201);
    }
  }
  await page.reload();
  measurements.set(
    'next page',
    await measure(page, page.getByRole('button', { name: 'Load more' }), {
      selector: 'tbody > tr:nth-child(52)',
    }),
  );
  const teams = page.getByRole('row', { name: /^Timing Team 51\b/ });
  await teams.getByRole('button', { name: 'Edit coaches' }).click();
  let dialog = page.getByRole('dialog');
  await dialog.getByLabel(coach.displayName).check();
  measurements.set(
    'assign coach',
    await measure(
      page,
      dialog.getByRole('button', { name: 'Save coaches' }),
      notice('coaches of Timing Team 51 are saved'),
    ),
  );
  await teams.getByRole('button', { name: 'Archive team' }).click();
  dialog = page.getByRole('dialog');
  measurements.set(
    'archive team',
    await measure(page, dialog.getByRole('button', { name: 'Archive team' }), notice('Timing Team 51 is archived')),
  );

  await page.getByRole('link', { name: 'Members' }).click();
  await page.getByLabel('Email address').fill('timing@e2e.example.org');
  await page.getByLabel('Name', { exact: true }).fill('Timing Member');
  measurements.set(
    'invite',
    await measure(page, page.getByRole('button', { name: 'Send invitation' }), notice('timing@e2e.example.org')),
  );
  await page.getByRole('button', { name: 'Revoke access for Timing Member' }).click();
  measurements.set(
    'revoke',
    await measure(
      page,
      page.getByRole('dialog').getByRole('button', { name: 'Revoke access' }),
      notice('Timing Member’s access is revoked'),
    ),
  );

  await page.getByRole('link', { name: 'Email deliveries' }).click();
  await expect(page.getByText(/no failed email deliveries/i)).toBeVisible();
  measurements.set(
    'list filter',
    await measure(
      page,
      page.getByLabel('Show'),
      {
        selector: 'tbody',
        text: coach.email,
      },
      'sent',
    ),
  );

  const heldPage = deferred();
  const queuedRecipient = 'held-queued@e2e.example.org';
  const queuedUrl = '**/email-deliveries?status=queued&limit=50';
  let queuedHeld = false;
  // Keep interception enabled until the overlapping requests finish. An expiring last route
  // can disable interception while Chromium is starting the sent request.
  await page.route(queuedUrl, async (route) => {
    queuedHeld = true;
    await heldPage.promise;
    await route.fulfill({
      json: {
        items: [
          {
            id: '00000000-0000-0000-0000-000000000001',
            recipient: queuedRecipient,
            status: 'queued',
            template: 'invitation',
            attemptCount: 0,
            createdAt: '2026-12-21T09:00:00Z',
          },
        ],
        nextCursor: null,
      },
    });
  });
  const filter = page.getByLabel('Show');
  const deliveries = page.getByRole('table', { name: 'Email deliveries' });
  const [superseded] = await Promise.all([
    measure(page, filter, notice('Load queued email deliveries: 1 entries loaded.'), 'queued'),
    (async () => {
      try {
        await expect.poll(() => queuedHeld, { intervals: [0, 10, 25] }).toBe(true);
        await expect(page.locator('.table-wrap')).toHaveAttribute('aria-busy', 'true');
        const [sent] = await Promise.all([
          page.waitForResponse('**/email-deliveries?status=sent&limit=50'),
          filter.selectOption('sent'),
        ]);
        expect(sent.ok()).toBe(true);
        await expect(deliveries.getByRole('cell', { name: coach.email, exact: true }).first()).toBeVisible();
      } finally {
        heldPage.resolve();
      }
    })(),
  ]);
  await expect(deliveries.getByRole('cell', { name: coach.email, exact: true }).first()).toBeVisible();
  await expect(page.getByText(queuedRecipient)).toHaveCount(0);
  await expect(page.getByRole('alert')).toBeEmpty();
  await page.unroute(queuedUrl);
  measurements.set('superseded list filter', superseded);

  for (const [action, measured] of measurements) {
    expect(measured.acknowledgement, `${action}: visible pending feedback`).not.toBeNull();
    expect(measured.acknowledgement, `${action}: milliseconds to acknowledgement`).toBeLessThanOrEqual(100);
  }
  const results = [...measurements.values()].map(({ result }) => result).sort((a, b) => a - b);
  expect(
    results[Math.ceil(results.length * 0.95) - 1],
    JSON.stringify(Object.fromEntries(measurements)),
  ).toBeLessThanOrEqual(1000);
});
