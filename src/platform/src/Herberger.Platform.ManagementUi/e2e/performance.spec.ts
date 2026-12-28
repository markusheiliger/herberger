import { expect, test, type Locator, type Page } from '@playwright/test';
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

  let releasePage: () => void = () => {};
  const heldPage = new Promise<void>((resolve) => {
    releasePage = resolve;
  });
  await page.route(
    '**/email-deliveries?status=queued&limit=50',
    async (route) => {
      await heldPage;
      await route.fulfill({ json: { items: [], nextCursor: null } });
    },
    { times: 1 },
  );
  const superseded = measure(
    page,
    page.getByLabel('Show'),
    notice('Load queued email deliveries: 0 entries loaded.'),
    'queued',
  );
  try {
    await expect(page.locator('.table-wrap')).toHaveAttribute('aria-busy', 'true');
    await page.getByLabel('Show').selectOption('sent');
    await expect(page.getByText(coach.email).first()).toBeVisible();
  } finally {
    releasePage();
  }
  measurements.set('superseded list filter', await superseded);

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
