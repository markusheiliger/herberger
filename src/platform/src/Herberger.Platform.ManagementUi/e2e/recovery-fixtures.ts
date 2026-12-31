import { expect, type Page } from '@playwright/test';

const api = '/api/management/v1';

export async function interruptionBeforeCreation(page: Page, submitPath: string, recordPath: string) {
  const ids: string[] = [];
  await page.route(`**${api}${submitPath}`, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback();
    const { creationId } = route.request().postDataJSON() as { creationId: string };
    ids.push(creationId);
    if (ids.length !== 1) return route.continue();
    await page.route(`**${api}${recordPath}/${creationId}`, (read) => read.fulfill({ status: 503 }), { times: 1 });
    await route.abort('failed');
  });
  return () => {
    expect(ids).toHaveLength(2);
    expect(ids[0]).toMatch(/^[0-9a-f-]{36}$/);
    expect(ids[1]).toBe(ids[0]);
  };
}

export async function lostRegistrationResponse(page: Page) {
  let submissions = 0;
  await page.route(`**${api}/staff-managers`, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback();
    submissions++;
    const response = await route.fetch();
    expect(response.status()).toBe(201);
    const location = response.headers().location;
    expect(location).toMatch(/^\/api\/management\/v1\/staff-managers\/[0-9a-f-]+$/);
    await page.route(`**${location}`, (read) => read.fulfill({ status: 503 }), { times: 1 });
    await route.abort('failed');
  });
  return () => expect(submissions).toBe(1);
}
