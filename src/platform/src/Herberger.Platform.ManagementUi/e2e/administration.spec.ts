import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { administrator, coach } from './environment';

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

test('an administrator signs in, invites, assigns, archives and revokes using only the keyboard', async ({ page }) => {
  const memberEmail = 'erin@e2e.example.org';
  const teamName = 'Under 15';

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
  await expect(page.getByRole('status')).toHaveText(`Invitation sent to ${memberEmail}.`);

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
  await expect(page.getByRole('row', { name: new RegExp(teamName) })).toContainText(coach.displayName);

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
