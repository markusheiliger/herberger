import { randomUUID } from 'node:crypto';
import { expect, test, type Locator } from '@playwright/test';
import {
  accountTimingLinksVariable,
  administrator,
  coach,
  timingSamples,
  type AccountTimingLinks,
} from './environment';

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
                resolve({ acknowledgement: Math.min(acknowledgement, elapsed), result: elapsed });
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
  const status = '[role="status"]';
  const accountLinks = JSON.parse(process.env[accountTimingLinksVariable] ?? '[]') as AccountTimingLinks[];
  for (let sample = 1; sample <= timingSamples; sample++) {
    const links = accountLinks[sample - 1];
    if (links === undefined) {
      throw new Error(`Provide invitation and recovery fixtures for every sample via ${accountTimingLinksVariable}.`);
    }
    const page = await browser.newPage({ baseURL: test.info().project.use.baseURL, ignoreHTTPSErrors: true });
    await page.context().grantPermissions(['clipboard-write']);
    const suffix = randomUUID().slice(0, 8);
    const memberName = `Timing Member ${suffix}`;
    const email = `timing.${suffix}@e2e.example.org`;
    const teamName = `Timing Team ${suffix}`;
    const renamedTeam = `Renamed ${teamName}`;
    const managerName = `Timing Manager ${suffix}`;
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
        status,
        `Invitation email queued for ${email}.`,
      );

      await page.getByRole('link', { name: 'Teams' }).click();
      await page.getByLabel('Team name').fill(teamName);
      const createTeam = page.getByRole('button', { name: 'Create team' });
      await record('create team', createTeam, status, `${teamName} is created.`);
      await page.getByLabel('Team name').fill(teamName);
      await record(
        'duplicate team',
        createTeam,
        '[role="alert"]',
        'An active team already has this name. Choose a different name.',
      );
      await page.getByRole('button', { name: `Edit coaches of ${teamName}` }).click();
      const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
      await coaches.getByLabel(coach.displayName).check();
      await record(
        'assign coaches',
        coaches.getByRole('button', { name: 'Save coaches' }),
        status,
        `The coaches of ${teamName} are saved.`,
      );

      await page.getByRole('button', { name: `Rename ${teamName}` }).click();
      const rename = page.getByRole('dialog', { name: `Rename ${teamName}` });
      await rename.getByLabel('New team name').fill(renamedTeam);
      await record(
        'rename team',
        rename.getByRole('button', { name: 'Save name' }),
        status,
        `The team is now called ${renamedTeam}.`,
      );

      await page.getByRole('link', { name: 'Members' }).click();
      await record(
        'grant administrator access',
        page.getByRole('button', { name: `Grant administrator access for ${memberName}` }),
        status,
        `${memberName} now has administrator access.`,
      );
      await page.getByRole('button', { name: `Revoke access for ${memberName}` }).click();
      await record(
        'revoke',
        page.getByRole('dialog').getByRole('button', { name: 'Revoke access' }),
        status,
        `${memberName}’s access is revoked.`,
      );
      await record(
        'reinvite',
        page.getByRole('button', { name: `Invite again ${memberName}` }),
        status,
        `A new invitation email for ${memberName} is queued.`,
      );

      await page.getByRole('link', { name: 'Teams' }).click();
      await page.getByRole('button', { name: `Archive team ${renamedTeam}` }).click();
      await record(
        'archive',
        page.getByRole('dialog').getByRole('button', { name: 'Archive team' }),
        status,
        `${renamedTeam} is archived.`,
      );

      await page.getByRole('link', { name: 'Staff Managers' }).click();
      await page.getByLabel(/^Name/).fill(managerName);
      await page.getByLabel(/^Contact email/).fill(`compute.${suffix}@e2e.example.org`);
      await record(
        'register Staff Manager',
        page.getByRole('button', { name: 'Register Staff Manager' }),
        'dialog[open] h2',
        `Secret for ${managerName}`,
      );
      await record(
        'copy Staff Manager secret',
        page.getByRole('button', { name: 'Copy secret' }),
        'dialog[open] [role="status"]',
        'Copied.',
      );
      await page.getByRole('button', { name: 'I have stored the secret' }).click();
      await page.getByRole('button', { name: `Revoke ${managerName}` }).click();
      await record(
        'revoke Staff Manager',
        page.getByRole('dialog').getByRole('button', { name: 'Revoke' }),
        status,
        `${managerName} lost access immediately. Open job attempts will be closed in the background. The revocation email is queued.`,
      );

      await page.getByRole('link', { name: 'Processing', exact: true }).click();
      await page.getByRole('button', { name: `Delete overlay video of timing-${sample}.mkv` }).click();
      await record(
        'delete artifact',
        page.getByRole('dialog').getByRole('button', { name: 'Delete results' }),
        status,
        `Overlay video of timing-${sample}.mkv was removed from coach access. Storage cleanup is queued.`,
      );

      await page.getByRole('link', { name: 'Media' }).click();
      await page.getByRole('button', { name: `Delete video timing-${sample}.mkv of Timing Match` }).click();
      await record(
        'delete video',
        page.getByRole('dialog').getByRole('button', { name: 'Delete video' }),
        status,
        `timing-${sample}.mkv was removed from coach access. Storage cleanup is queued.`,
      );

      await page.getByRole('link', { name: 'Email deliveries' }).click();
      const retryEmail = `retry-${sample}@e2e.example.org`;
      await record(
        'retry email',
        page.getByRole('button', { name: `Retry email to ${retryEmail}` }),
        status,
        `The email to ${retryEmail} is queued again.`,
      );

      await page.getByRole('link', { name: 'Settings' }).click();
      const notifications = page.getByRole('checkbox', { name: 'Send me notification emails' });
      const enabled = !(await notifications.isChecked());
      await notifications.setChecked(enabled);
      await record(
        'save settings',
        page.getByRole('button', { name: 'Save settings' }),
        status,
        enabled ? 'You will receive notification emails.' : 'You will no longer receive notification emails.',
      );

      await record('sign out', page.getByRole('button', { name: 'Sign out' }), status, 'You are signed out.');
      await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();

      const newPassword = 'new club account password';
      const fillPassword = async () => {
        await page.getByLabel('New password', { exact: true }).fill(newPassword);
        await page.getByLabel('Repeat the new password').fill(newPassword);
      };
      await page.goto(`/invitations/${encodeURIComponent(links.invitation)}`);
      await fillPassword();
      await record(
        'activate invitation',
        page.getByRole('button', { name: 'Activate account' }),
        status,
        'Your account is active.',
      );

      await page.goto('/recovery');
      await page.getByLabel('Email address').fill(links.email);
      await record(
        'request password reset',
        page.getByRole('button', { name: 'Send reset link' }),
        status,
        'Reset link request accepted.',
      );

      await page.goto(`/recovery/${encodeURIComponent(links.recovery)}`);
      await fillPassword();
      await record(
        'reset password',
        page.getByRole('button', { name: 'Change password' }),
        status,
        'Your password is changed.',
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
