import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { administrator, coach } from './environment';
import { seedKeyboardFixtures, withFailedKeyboardDelivery } from './keyboard-fixtures';

/** Presses Tab until the target has focus, proving it is reachable with the keyboard alone. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  for (let presses = 0; presses < 60; presses++) {
    if (await target.evaluate((element) => element === document.activeElement)) {
      return;
    }
    await page.keyboard.press('Tab');
  }
  throw new Error('The element could not be reached with Tab.');
}

async function keyboardFill(page: Page, field: Locator, value: string): Promise<void> {
  await tabTo(page, field);
  await page.keyboard.type(value);
}

async function keyboardPress(page: Page, button: Locator): Promise<void> {
  await tabTo(page, button);
  await page.keyboard.press('Enter');
}

async function signIn(page: Page, email: string, password: string): Promise<void> {
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL((url) => url.pathname !== '/sign-in');
}

async function expectAccessible(page: Page): Promise<void> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  expect(results.violations, results.violations.map((v) => `${v.id}: ${v.help}`).join('\n')).toEqual([]);
}

test('an administrator completes the club administration tasks using only the keyboard', async ({ page, context }) => {
  seedKeyboardFixtures();
  const memberEmail = 'erin@e2e.example.org';
  const teamName = 'Under 15';
  const renamedTeam = 'Under 16';

  await page.goto('/sign-in');
  await keyboardFill(page, page.getByLabel('Email address'), administrator.email);
  await keyboardFill(page, page.getByLabel('Password'), administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();

  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeFocused();

  await keyboardFill(page, page.getByLabel('Email address'), memberEmail);
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Erin Example');
  await keyboardPress(page, page.getByRole('button', { name: 'Send invitation' }));
  await expect(page.getByRole('status')).toContainText(`Invitation sent to ${memberEmail}.`);

  await keyboardPress(page, page.getByRole('button', { name: 'Grant administrator access for Erin Example' }));
  await expect(page.getByRole('status')).toContainText('Erin Example now has administrator access.');
  await keyboardPress(page, page.getByRole('button', { name: 'Remove administrator access for Erin Example' }));
  const demote = page.getByRole('dialog', { name: 'Remove administrator access' });
  await expect(demote.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, demote.getByRole('button', { name: 'Remove administrator access' }));
  await expect(page.getByRole('status')).toContainText('Erin Example no longer has administrator access.');

  await keyboardPress(page, page.getByRole('link', { name: 'Teams' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Teams' })).toBeVisible();
  await keyboardFill(page, page.getByLabel('Team name'), teamName);
  await keyboardPress(page, page.getByRole('button', { name: 'Create team' }));
  await expect(page.getByRole('status')).toContainText(`${teamName} is created.`);

  await keyboardPress(page, page.getByRole('button', { name: `Edit coaches of ${teamName}` }));
  const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
  await tabTo(page, coaches.getByLabel(coach.displayName));
  await page.keyboard.press('Space');
  await keyboardPress(page, coaches.getByRole('button', { name: 'Save coaches' }));
  await expect(page.getByRole('status')).toContainText(`The coaches of ${teamName} are saved.`);
  await expect(page.getByRole('row', { name: new RegExp(teamName) })).toContainText('1 coach');

  await keyboardPress(page, page.getByRole('button', { name: `Rename ${teamName}` }));
  const rename = page.getByRole('dialog', { name: `Rename ${teamName}` });
  await expect(rename.getByLabel('New team name')).toBeFocused();
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type(renamedTeam);
  await keyboardPress(page, rename.getByRole('button', { name: 'Save name' }));
  await expect(page.getByRole('status')).toContainText(`The team is now called ${renamedTeam}.`);

  await keyboardPress(page, page.getByRole('button', { name: `Archive team ${renamedTeam}` }));
  const archive = page.getByRole('dialog', { name: 'Archive team' });
  await expect(archive.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, archive.getByRole('button', { name: 'Archive team' }));
  await expect(page.getByRole('status')).toContainText(`${renamedTeam} is archived.`);

  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('button', { name: 'Revoke access for Erin Example' }));
  const revoke = page.getByRole('dialog', { name: 'Revoke access' });
  await expect(revoke.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, revoke.getByRole('button', { name: 'Revoke access' }));
  await expect(page.getByRole('status')).toContainText('Erin Example’s access is revoked.');
  await keyboardPress(page, page.getByRole('button', { name: 'Invite again Erin Example' }));
  await expect(page.getByRole('status')).toContainText('A new invitation to Erin Example is on its way.');

  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Keyboard registration');
  await keyboardFill(page, page.getByLabel('Contact email'), 'keyboard-registration@e2e.example.org');
  await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));
  const secret = page.getByRole('dialog', { name: 'Secret for Keyboard registration' });
  await expect(secret.getByRole('button', { name: 'Copy secret' })).toBeFocused();
  await expect(secret.getByLabel('Secret', { exact: true })).toHaveValue(/^hm_/);
  await context.grantPermissions(['clipboard-write']);
  await page.keyboard.press('Enter');
  await expect(secret.getByText('Copied.')).toBeVisible();
  await keyboardPress(page, secret.getByRole('button', { name: 'I have stored the secret' }));
  await expect(secret).toBeHidden();
  await expect(page.getByLabel('Secret', { exact: true })).toHaveCount(0);
  await keyboardPress(page, page.getByRole('button', { name: 'Show jobs of Keyboard fixture rig' }));
  const jobs = page.getByRole('dialog', { name: 'Jobs of Keyboard fixture rig' });
  await expect(jobs.getByRole('button', { name: 'Close' })).toBeFocused();
  await expect(jobs.getByRole('row', { name: /render/i })).toContainText('Succeeded');
  await page.keyboard.press('Escape');
  await expect(page.getByRole('button', { name: 'Show jobs of Keyboard fixture rig' })).toBeFocused();
  await keyboardPress(page, page.getByRole('button', { name: 'Revoke Keyboard registration' }));
  const revokeManager = page.getByRole('dialog', { name: 'Revoke Staff Manager' });
  await expect(revokeManager.getByRole('button', { name: 'Cancel' })).toBeFocused();
  const revocation = page.waitForResponse(
    (response) => response.request().method() === 'POST' && /\/staff-managers\/[^/]+\/revoke$/.test(response.url()),
  );
  await keyboardPress(page, revokeManager.getByRole('button', { name: 'Revoke' }));
  const managerRow = page.getByRole('row', { name: /Keyboard registration/ });
  await expect(managerRow).toContainText('Revoked');
  const revoked = (await (await revocation).json()) as { id: string };
  await expect
    .poll(
      async () => {
        const read = await page.request.get(`/api/management/v1/staff-managers/${revoked.id}`);
        expect(read.ok()).toBe(true);
        return ((await read.json()) as { settlementStatus: string }).settlementStatus;
      },
      { timeout: 8000 },
    )
    .toBe('completed');
  await keyboardPress(page, managerRow.getByRole('button', { name: 'Check settlement' }));
  await expect(managerRow.getByText('Settlement complete')).toBeFocused();

  await keyboardPress(page, page.getByRole('link', { name: 'Processing', exact: true }));
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  await tabTo(page, page.getByLabel('Show'));
  await page.keyboard.press('c');
  await expect(page.getByLabel('Show')).toHaveValue('completed');
  const analysis = page.getByRole('row', { name: /keyboard-derby\.mp4/ });
  await expect(analysis).toContainText('Completed');
  await expect(analysis).toContainText('Overlay video');
  await keyboardPress(page, analysis.getByRole('button', { name: 'Delete overlay video of keyboard-derby.mp4' }));
  const deleteResults = page.getByRole('dialog', { name: 'Delete results' });
  await expect(deleteResults.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, deleteResults.getByRole('button', { name: 'Delete results' }));
  await expect(page.getByRole('status')).toContainText('Overlay video of keyboard-derby.mp4 is hidden');
  await expect(analysis.getByRole('button', { name: /Delete overlay video/ })).toHaveCount(0);

  await keyboardPress(page, page.getByRole('link', { name: 'Media' }));
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  const media = page.getByRole('row', { name: /keyboard-derby\.mp4/ });
  await expect(media).toContainText('Keyboard derby');
  await keyboardPress(page, media.getByRole('button', { name: /Delete video/ }));
  const deleteVideo = page.getByRole('dialog', { name: 'Delete video' });
  await expect(deleteVideo.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, deleteVideo.getByRole('button', { name: 'Delete video' }));
  await expect(page.getByRole('status')).toContainText('keyboard-derby.mp4 is hidden');
  await expect(media).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'Storage cleanup' })).toBeVisible();

  await withFailedKeyboardDelivery(async (delivery) => {
    await keyboardPress(page, page.getByRole('link', { name: 'Email deliveries' }));
    await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
    await keyboardPress(page, page.getByRole('button', { name: `Retry email to ${delivery}` }));
    await expect(page.getByRole('status')).toContainText(`The email to ${delivery} is queued again.`);
    await keyboardPress(page, page.getByRole('button', { name: 'Check retry status' }));
    await expect(page.getByText(new RegExp(`${delivery}: (Queued|Sent)`))).toBeFocused();
  });

  const denied = await page.request.get('/api/staff/v1/manager/me');
  expect(denied.status()).toBe(401);
  await keyboardPress(page, page.getByRole('link', { name: 'Access denials' }));
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  const denial = page.getByRole('row', { name: /GET \/api\/staff\/v1\/manager\/me/ });
  await expect(denial.getByRole('cell', { name: 'Not signed in' })).toBeVisible();

  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  const setting = page.getByRole('checkbox', { name: 'Send me notification emails' });
  await expect(setting).toBeChecked();
  await tabTo(page, setting);
  await page.keyboard.press('Space');
  await keyboardPress(page, page.getByRole('button', { name: 'Save settings' }));
  await expect(page.getByRole('status')).toContainText('You will no longer receive notification emails.');
  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  await expect(setting).not.toBeChecked();
  await tabTo(page, setting);
  await page.keyboard.press('Space');
  await keyboardPress(page, page.getByRole('button', { name: 'Save settings' }));
  await expect(page.getByRole('status')).toContainText('You will receive notification emails.');

  await keyboardPress(page, page.getByRole('button', { name: 'Sign out' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
});

test('every page has no WCAG 2.2 AA violations', async ({ page }) => {
  for (const path of ['/sign-in', '/recovery', '/recovery/unknown-token', '/invitations/unknown-token', '/missing']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expectAccessible(page);
  }

  await signIn(page, administrator.email, administrator.password);
  for (const [path, title] of [
    ['/members', 'Members'],
    ['/teams', 'Teams'],
    ['/media', 'Media'],
    ['/analyses', 'Processing status'],
    ['/staff-managers', 'Staff Managers'],
    ['/email-deliveries', 'Email deliveries'],
    ['/access-denials', 'Access denials'],
    ['/settings', 'Settings'],
  ] as const) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
    await expect(page).toHaveTitle(`${title} – Herberger club administration`);
    await expectAccessible(page);
  }

  await page.goto('/members');
  await page.getByRole('button', { name: 'Revoke access for Casey Coach' }).click();
  await expect(page.getByRole('dialog', { name: 'Revoke access' })).toBeVisible();
  await expectAccessible(page);
});

test('pending feedback appears within 100 ms', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();

  // Hold the request so the pending state is observable, then measure from the click to aria-busy.
  await page.route('**/api/management/v1/members/invitations', async (route) => {
    await new Promise((resolve) => setTimeout(resolve, 1500));
    await route.continue();
  });
  await page.getByLabel('Email address').fill(`slow.${Date.now().toString(36)}@e2e.example.org`);
  await page.getByLabel('Name', { exact: true }).fill('Slow Request');

  const button = page.getByRole('button', { name: 'Send invitation' });
  const measurement = button.evaluate(
    (element) =>
      new Promise<number>((resolve) => {
        let clicked = 0;
        element.addEventListener('click', () => (clicked = performance.now()), { capture: true, once: true });
        new MutationObserver((_, observer) => {
          if (element.getAttribute('aria-busy') === 'true') {
            observer.disconnect();
            resolve(performance.now() - clicked);
          }
        }).observe(element, { attributes: true });
      }),
  );
  await button.click();
  expect(await measurement).toBeLessThan(100);
  await expect(page.getByRole('status')).toContainText('Invitation sent to');
});

test('there are no coaching screens, and a coach is told whom to ask', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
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
    await expect(page.getByRole('main').getByRole('link', { name: 'Back to club administration' })).toBeVisible();
  }

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(navigation).toBeHidden();
  await signIn(page, coach.email, coach.password);
  await expect(page.getByRole('heading', { level: 1, name: 'No permission' })).toBeVisible();
  await expect(page.getByText(/Ask Club administrator, one of the club’s administrators/)).toBeVisible();
  await expectAccessible(page);
});

test('administration reflows and preserves usable targets at 320 CSS pixels', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  await page.setViewportSize({ width: 320, height: 900 });
  for (const path of ['/members', '/teams', '/email-deliveries', '/access-denials', '/settings']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
    for (const button of await page.getByRole('main').getByRole('button').all()) {
      const label = (await button.innerText()).trim();
      const box = await button.boundingBox();
      expect(box?.width, label).toBeGreaterThanOrEqual(24);
      expect(box?.height, label).toBeGreaterThanOrEqual(24);
      await expect(button).toHaveAccessibleName(new RegExp(label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')));
    }
  }
});

test('an unavailable creation response is reconciled by its exact ID without replay', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  let submissions = 0;
  let creationId = '';
  await page.route('**/api/management/v1/members/invitations', async (route) => {
    submissions++;
    creationId = String(route.request().postDataJSON().creationId);
    expect((await route.fetch({ maxRetries: 0 })).status()).toBe(201);
    await route.abort();
  });
  const check = page.waitForRequest(
    (request) => creationId !== '' && request.method() === 'GET' && request.url().endsWith(`/members/${creationId}`),
  );
  const email = 'reconciled@e2e.example.org';
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Name', { exact: true }).fill('Reconciled Member');
  await page.getByRole('button', { name: 'Send invitation' }).click();
  await check;
  await expect(page.getByRole('status')).toContainText(email);
  await expect(page.getByRole('row', { name: /Reconciled Member/ })).toHaveCount(1);
  expect(submissions).toBe(1);
});

test('a failed form submission is announced and empty lists give guidance', async ({ page }) => {
  await signIn(page, administrator.email, administrator.password);
  await page.getByRole('button', { name: 'Send invitation' }).click();
  await expect(page.getByRole('alert')).not.toBeEmpty();
  await expect(page.getByRole('alert')).toHaveAttribute('aria-live', 'assertive');
  await page.goto('/email-deliveries');
  await expect(page.getByText(/no failed email deliveries/i)).toBeVisible();
});
