import { randomUUID } from 'node:crypto';
import { expect, test, type Locator } from '@playwright/test';
import { administrator, coach } from './environment';

interface Timing {
  acknowledgement: number;
  result: number;
}

async function measure(button: Locator, resultSelector: string, resultText: string): Promise<Timing> {
  const measurement = await button.evaluateHandle(
    (element, { selector, text }) => {
      const done = new Promise<Timing>((resolve, reject) => {
        element.addEventListener(
          'click',
          () => {
            const started = performance.now();
            let acknowledgement = Number.POSITIVE_INFINITY;
            const visible = (target: Element) =>
              target.getClientRects().length > 0 && getComputedStyle(target).visibility === 'visible';
            const sample = () => {
              const elapsed = performance.now() - started;
              if (element.getAttribute('aria-busy') === 'true' && visible(element)) {
                acknowledgement = Math.min(acknowledgement, elapsed);
              }
              if (
                Array.from(document.querySelectorAll(selector)).some(
                  (target) => target.textContent?.trim() === text && visible(target),
                )
              ) {
                resolve({ acknowledgement, result: elapsed });
              } else if (elapsed >= 5000) {
                reject(new Error(`No visible final result: ${text}`));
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
    { selector: resultSelector, text: resultText },
  );
  try {
    await button.click();
    return await measurement.evaluate(({ done }) => done);
  } finally {
    await measurement.dispose();
  }
}

test('management actions acknowledge within 100 ms and 95% finish within 1 s', async ({ browser }) => {
  const timings: Array<Timing & { action: string }> = [];
  for (let sample = 0; sample < 4; sample++) {
    const page = await browser.newPage({ baseURL: test.info().project.use.baseURL, ignoreHTTPSErrors: true });
    const suffix = randomUUID().slice(0, 8);
    const memberName = `Timing Member ${suffix}`;
    const email = `timing.${suffix}@e2e.example.org`;
    const teamName = `Timing Team ${suffix}`;
    const record = async (action: string, button: Locator, selector: string, text: string) => {
      timings.push({ action, ...(await measure(button, selector, text)) });
    };
    try {
      await page.goto('/sign-in');
      await page.getByLabel('Email address').fill(administrator.email);
      await page.getByLabel('Password').fill(administrator.password);
      await record('sign in', page.getByRole('button', { name: 'Sign in', exact: true }), 'h1', 'Members');

      await page.getByLabel('Email address').fill(email);
      await page.getByLabel('Name', { exact: true }).fill(memberName);
      await record(
        'invite',
        page.getByRole('button', { name: 'Send invitation' }),
        '[role="status"]',
        `Invitation email queued for ${email}.`,
      );

      await page.getByRole('link', { name: 'Teams' }).click();
      await page.getByLabel('Team name').fill(teamName);
      await page.getByRole('button', { name: 'Create team' }).click();
      await expect(page.getByRole('status')).toHaveText(`${teamName} is created.`);
      await page.getByRole('button', { name: `Edit coaches of ${teamName}` }).click();
      const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
      await coaches.getByLabel(coach.displayName).check();
      await record(
        'assign coaches',
        coaches.getByRole('button', { name: 'Save coaches' }),
        '[role="status"]',
        `The coaches of ${teamName} are saved.`,
      );

      await page.getByRole('link', { name: 'Members' }).click();
      await page.getByRole('button', { name: `Revoke access for ${memberName}` }).click();
      await record(
        'revoke',
        page.getByRole('dialog').getByRole('button', { name: 'Revoke access' }),
        '[role="status"]',
        `${memberName}’s access is revoked.`,
      );

      await page.getByRole('link', { name: 'Teams' }).click();
      await page.getByRole('button', { name: `Archive team ${teamName}` }).click();
      await record(
        'archive',
        page.getByRole('dialog').getByRole('button', { name: 'Archive team' }),
        '[role="status"]',
        `${teamName} is archived.`,
      );
    } finally {
      await page.close();
    }
  }

  for (const { action, acknowledgement } of timings) {
    expect.soft(acknowledgement, `${action} acknowledgement in milliseconds`).toBeLessThanOrEqual(100);
  }
  const fast = timings.filter(({ result }) => result <= 1000).length;
  expect(
    fast / timings.length,
    `Actions exceeding 1 s: ${JSON.stringify(timings.filter(({ result }) => result > 1000))}`,
  ).toBeGreaterThanOrEqual(0.95);
});
