import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { administrator, coach, failedDeliveryRecipient, mediaFixture } from './environment';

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

async function keyboardSignIn(page: Page): Promise<void> {
  await page.goto('/sign-in');
  await keyboardFill(page, page.getByLabel('Email address'), administrator.email);
  await keyboardFill(page, page.getByLabel('Password'), administrator.password);
  await keyboardPress(page, page.getByRole('button', { name: 'Sign in' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();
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

test('an administrator signs in, invites, assigns, archives and revokes using only the keyboard', async ({ page }) => {
  const suffix = Date.now().toString(36);
  const memberEmail = `erin.${suffix}@e2e.example.org`;
  const teamName = `U15 ${suffix}`;

  await keyboardSignIn(page);

  // On a fresh page the skip link is the first stop, and it moves focus to the main content.
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Members' })).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('main')).toBeFocused();

  await keyboardFill(page, page.getByLabel('Email address'), memberEmail);
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), 'Erin Example');
  await keyboardPress(page, page.getByRole('button', { name: 'Send invitation' }));
  await expect(page.getByRole('status')).toHaveText(`Invitation to ${memberEmail} is queued for delivery.`);

  await keyboardPress(page, page.getByRole('link', { name: 'Teams' }));
  await expect(page.getByRole('heading', { level: 1, name: 'Teams' })).toBeVisible();
  await keyboardFill(page, page.getByLabel('Team name'), teamName);
  await keyboardPress(page, page.getByRole('button', { name: 'Create team' }));
  await expect(page.getByRole('status')).toHaveText(`${teamName} is created.`);

  await keyboardPress(page, page.getByRole('button', { name: `Edit coaches of ${teamName}` }));
  const coaches = page.getByRole('dialog', { name: `Coaches of ${teamName}` });
  await tabTo(page, coaches.getByLabel(coach.displayName));
  await page.keyboard.press('Space');
  await keyboardPress(page, coaches.getByRole('button', { name: 'Save coaches' }));
  await expect(page.getByRole('status')).toHaveText(`The coaches of ${teamName} are saved.`);
  await keyboardPress(page, page.getByRole('button', { name: `View coaches of ${teamName}` }));
  const roster = page.getByRole('dialog', { name: `Assigned coaches of ${teamName}` });
  await expect(roster.getByRole('cell', { name: coach.displayName })).toBeVisible();
  await keyboardPress(page, roster.getByRole('button', { name: 'Close' }));

  await keyboardPress(page, page.getByRole('button', { name: `Archive team ${teamName}` }));
  const archive = page.getByRole('dialog', { name: 'Archive team' });
  await expect(archive.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, archive.getByRole('button', { name: 'Archive team' }));
  await expect(page.getByRole('status')).toHaveText(`${teamName} is archived.`);

  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('button', { name: 'Revoke access for Erin Example' }));
  const revoke = page.getByRole('dialog', { name: 'Revoke access' });
  await expect(revoke.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await keyboardPress(page, revoke.getByRole('button', { name: 'Revoke access' }));
  await expect(page.getByRole('status')).toHaveText('Erin Example’s access is revoked.');
});

test('an administrator registers and revokes a Staff Manager by keyboard', async ({ page }) => {
  const name = `Keyboard rig ${Date.now().toString(36)}`;
  const email = 'keyboard-rig@e2e.example.org';
  await keyboardSignIn(page);
  await keyboardPress(page, page.getByRole('link', { name: 'Staff Managers' }));
  await keyboardFill(page, page.getByLabel('Name', { exact: true }), name);
  await keyboardFill(page, page.getByLabel('Contact email'), email);
  await keyboardPress(page, page.getByRole('button', { name: 'Register Staff Manager' }));

  const secret = page.getByRole('dialog', { name: `Secret for ${name}` });
  await expect(secret.getByRole('button', { name: 'Copy secret' })).toBeFocused();
  await expect(secret.getByLabel('Secret')).toHaveValue(/^hm_/);
  await expectAccessible(page);
  await keyboardPress(page, secret.getByRole('button', { name: 'I have stored the secret' }));
  await expect(secret).toBeHidden();
  await expect(page.getByRole('status')).toHaveText(`${name} is registered. Copy its secret now.`);

  const opener = page.getByRole('button', { name: `Revoke ${name}` });
  await keyboardPress(page, opener);
  const revoke = page.getByRole('dialog', { name: 'Revoke Staff Manager' });
  await expect(revoke.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expectAccessible(page);
  await page.keyboard.press('Escape');
  await expect(opener).toBeFocused();
  await keyboardPress(page, opener);
  await keyboardPress(page, revoke.getByRole('button', { name: 'Revoke', exact: true }));
  await expect(revoke).toBeHidden();
  await expect(page.getByRole('status')).toHaveText(
    `${name} is revoked. Its running attempts ended, and a notice to ${email} is queued for delivery.`,
  );
  await expect(page.getByRole('row').filter({ hasText: name }).getByRole('cell', { name: 'Revoked' })).toBeVisible();
  await expectAccessible(page);
});

test('an administrator retries a failed email and deletes a video by keyboard', async ({ page }) => {
  await keyboardSignIn(page);
  await keyboardPress(page, page.getByRole('link', { name: 'Email deliveries' }));
  await keyboardPress(page, page.getByRole('button', { name: `Retry email to ${failedDeliveryRecipient}` }));
  await expect(page.getByRole('status')).toHaveText(`The email to ${failedDeliveryRecipient} is queued again.`);
  await expectAccessible(page);

  await keyboardPress(page, page.getByRole('link', { name: 'Media' }));
  await keyboardPress(
    page,
    page.getByRole('button', { name: `Delete video ${mediaFixture.fileName} of ${mediaFixture.matchTitle}` }),
  );
  const deletion = page.getByRole('dialog', { name: 'Delete video' });
  await expect(deletion.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expectAccessible(page);
  await keyboardPress(page, deletion.getByRole('button', { name: 'Delete video' }));
  await expect(deletion).toBeHidden();
  await expect(page.getByRole('status')).toHaveText(
    `${mediaFixture.fileName} is no longer available. Storage cleanup is queued.`,
  );
  await expect(page.getByRole('cell', { name: mediaFixture.fileName })).toHaveCount(0);
  await expectAccessible(page);
});

test('an administrator changes and restores notification settings by keyboard', async ({ page }) => {
  await keyboardSignIn(page);
  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  const notifications = page.getByRole('checkbox', { name: 'Send me notification emails' });
  const save = page.getByRole('button', { name: 'Save settings' });
  await expect(notifications).toBeChecked();
  await tabTo(page, notifications);
  await page.keyboard.press('Space');
  await keyboardPress(page, save);
  await expect(page.getByRole('status')).toHaveText('You will no longer receive notification emails.');
  await expectAccessible(page);

  await keyboardPress(page, page.getByRole('link', { name: 'Members' }));
  await keyboardPress(page, page.getByRole('link', { name: 'Settings' }));
  await expect(notifications).not.toBeChecked();
  await tabTo(page, notifications);
  await page.keyboard.press('Space');
  await keyboardPress(page, save);
  await expect(page.getByRole('status')).toHaveText('You will receive notification emails.');
  await expectAccessible(page);
});

test('every page has no WCAG 2.2 AA violations', async ({ page }) => {
  for (const path of ['/sign-in', '/recovery', '/recovery/unknown-token', '/invitations/unknown-token']) {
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
  await expect(page.getByRole('status')).toContainText('is queued for delivery.');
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
  }

  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, coach.email, coach.password);
  await expect(page.getByRole('heading', { level: 1, name: 'No permission' })).toBeVisible();
  await expect(page.getByText(/one of the club’s administrators/)).toBeVisible();
  await expectAccessible(page);
});
