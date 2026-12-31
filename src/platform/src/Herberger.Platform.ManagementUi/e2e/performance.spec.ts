import { expect, test, type Locator, type Page } from '@playwright/test';
import { administrator, coach } from './environment';

type Timing = { acknowledgement: number; completion: number };

const pendingButton = 'button[aria-busy="true"]';
const pendingList = '.list-status';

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
  event: 'click' | 'change',
  pending: string,
  final: string,
  act: () => Promise<unknown> = () => trigger.click(),
): Promise<Timing> {
  await trigger.evaluate(
    (element, { event, pending, final }) => {
      element.addEventListener(
        event,
        () => {
          const start = performance.now();
          let acknowledgement: number | undefined;
          const observer = new MutationObserver(() => {
            const indicator = document.querySelector(pending);
            if (indicator?.textContent?.trim() && indicator.getClientRects().length > 0) {
              acknowledgement ??= performance.now() - start;
            }
            if (document.body.textContent?.includes(final)) {
              observer.disconnect();
              document.body.dataset.timing = JSON.stringify({
                acknowledgement: acknowledgement ?? -1,
                completion: performance.now() - start,
              });
            }
          });
          delete document.body.dataset.timing;
          observer.observe(document.body, { subtree: true, attributes: true, childList: true, characterData: true });
        },
        { capture: true, once: true },
      );
    },
    { event, pending, final },
  );
  await act();
  return readTiming(page, 'data-timing');
}

test('management actions acknowledge within 100 ms and their p95 finishes within one second', async ({ page }) => {
  const timings: Array<[string, Timing]> = [];
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(administrator.email);
  await page.getByLabel('Password').fill(administrator.password);
  timings.push([
    'sign in',
    await measure(page, page.getByRole('button', { name: 'Sign in' }), 'click', pendingButton, 'Invite a member'),
  ]);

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

  await page.getByLabel('Email address').fill('timing@e2e.example.org');
  await page.getByLabel('Name', { exact: true }).fill('Timing Member');
  timings.push([
    'invite',
    await measure(
      page,
      page.getByRole('button', { name: 'Send invitation' }),
      'click',
      pendingButton,
      'Invitation sent to timing@e2e.example.org.',
    ),
  ]);
  await page.getByRole('button', { name: 'Revoke access for Timing Member' }).click();
  timings.push([
    'revoke',
    await measure(
      page,
      page.getByRole('dialog').getByRole('button', { name: 'Revoke access' }),
      'click',
      pendingButton,
      'Timing Member’s access is revoked.',
    ),
  ]);

  await page.getByRole('link', { name: 'Teams' }).click();
  await page.getByLabel('Team name').fill('Timing team');
  await page.getByRole('button', { name: 'Create team' }).click();
  await page.getByRole('button', { name: 'Edit coaches of Timing team' }).click();
  await page.getByRole('dialog').getByLabel(coach.displayName).check();
  timings.push([
    'assign coaches',
    await measure(
      page,
      page.getByRole('button', { name: 'Save coaches' }),
      'click',
      pendingButton,
      'The coaches of Timing team are saved.',
    ),
  ]);
  await page.getByRole('button', { name: 'Archive team Timing team' }).click();
  timings.push([
    'archive',
    await measure(
      page,
      page.getByRole('dialog').getByRole('button', { name: 'Archive team' }),
      'click',
      pendingButton,
      'Timing team is archived.',
    ),
  ]);

  await page.route(/\/api\/management\/v1\/teams\?/, async (route) => {
    const url = new URL(route.request().url());
    url.searchParams.set('limit', '1');
    await route.continue({ url: url.href });
  });
  await page.goto('/teams');
  timings.push([
    'paged read',
    await measure(page, page.getByRole('button', { name: 'Load more' }), 'click', pendingList, '2 shown'),
  ]);

  await page.getByRole('link', { name: 'Email deliveries' }).click();
  const filter = page.getByLabel('Show');
  timings.push([
    'filter',
    await measure(page, filter, 'change', pendingList, coach.email, () => filter.selectOption('sent')),
  ]);

  for (const [action, timing] of timings) {
    expect(timing.acknowledgement, `${action} showed no pending state`).toBeGreaterThanOrEqual(0);
    expect(timing.acknowledgement, `${action} acknowledgement (ms)`).toBeLessThanOrEqual(100);
  }
  const durations = timings.map(([, timing]) => timing.completion).sort((a, b) => a - b);
  expect(durations[Math.ceil(0.95 * durations.length) - 1], JSON.stringify(timings)).toBeLessThanOrEqual(1000);
});
