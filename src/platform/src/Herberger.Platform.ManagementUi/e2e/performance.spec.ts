import { expect, test, type Locator, type Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { administrator, coach } from './environment';

async function measure(page: Page, button: Locator, resultSelector: string, resultText: string) {
  await button.evaluate(
    (element, { resultSelector, resultText }) => {
      for (const mark of ['action-start', 'action-pending', 'action-result']) {
        performance.clearMarks(mark);
      }

      const isVisible = (node: Element) =>
        node.getClientRects().length > 0 && getComputedStyle(node).visibility === 'visible';

      element.addEventListener(
        'click',
        () => {
          performance.mark('action-start');
          const observer = new MutationObserver(() => {
            if (
              performance.getEntriesByName('action-pending').length === 0 &&
              element.getAttribute('aria-busy') === 'true' &&
              isVisible(element)
            ) {
              performance.mark('action-pending');
            }
            const result = document.querySelector(resultSelector);
            if (result?.textContent?.trim() === resultText && isVisible(result)) {
              performance.mark('action-result');
              observer.disconnect();
            }
          });
          observer.observe(document.body, { attributes: true, characterData: true, childList: true, subtree: true });
        },
        { capture: true, once: true },
      );
    },
    { resultSelector, resultText },
  );

  await button.click();
  const result = page.locator(resultSelector);
  await expect(result).toHaveText(resultText);
  await expect(result).toBeVisible();

  return page.evaluate(() => {
    const start = performance.getEntriesByName('action-start')[0]?.startTime;
    const pending = performance.getEntriesByName('action-pending')[0]?.startTime;
    const result = performance.getEntriesByName('action-result')[0]?.startTime;
    if (start === undefined || pending === undefined || result === undefined) {
      throw new Error('The click, visible pending state, or visible final result was not observed.');
    }
    return { acknowledgement: pending - start, completion: result - start };
  });
}

test('management actions acknowledge within 100 ms and reach p95 completion within 1 s', async ({ page }) => {
  const samples: { action: string; acknowledgement: number; completion: number }[] = [];
  const record = async (action: string, button: Locator, message: string, selector = '[role="status"]') => {
    samples.push({ action, ...(await measure(page, button, selector, message)) });
  };

  // Twenty samples let the nearest-rank p95 distinguish one slow action from a missed budget.
  for (let round = 0; round < 4; round++) {
    const suffix = randomUUID().slice(0, 8);
    const email = `timing.${suffix}@e2e.example.org`;
    const memberName = `Timing Member ${suffix}`;
    const teamName = `Timing Team ${suffix}`;

    await page.context().clearCookies();
    await page.goto('/sign-in');
    await page.getByLabel('Email address').fill(administrator.email);
    await page.getByLabel('Password').fill(administrator.password);
    await record('sign in', page.getByRole('button', { name: 'Sign in' }), 'Members', 'h1');

    await page.getByLabel('Email address').fill(email);
    await page.getByLabel('Name', { exact: true }).fill(memberName);
    await record(
      'invite',
      page.getByRole('button', { name: 'Send invitation' }),
      `Invitation queued for ${email}. Check Email deliveries for its status.`,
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
      `The coaches of ${teamName} are saved.`,
    );

    await page.getByRole('button', { name: `Archive team ${teamName}` }).click();
    const archive = page.getByRole('dialog', { name: 'Archive team' });
    await record('archive', archive.getByRole('button', { name: 'Archive team' }), `${teamName} is archived.`);

    await page.getByRole('link', { name: 'Members' }).click();
    await page.getByRole('button', { name: `Revoke access for ${memberName}` }).click();
    const revoke = page.getByRole('dialog', { name: 'Revoke access' });
    await record('revoke', revoke.getByRole('button', { name: 'Revoke access' }), `${memberName}’s access is revoked.`);
  }

  for (const { action, acknowledgement } of samples) {
    expect(acknowledgement, `${action} acknowledgement (ms)`).toBeLessThanOrEqual(100);
  }
  const completions = samples.map(({ completion }) => completion).sort((a, b) => a - b);
  expect(completions[Math.ceil(completions.length * 0.95) - 1], 'p95 completion (ms)').toBeLessThanOrEqual(1_000);
});
