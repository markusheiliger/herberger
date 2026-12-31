import { expect, type APIRequestContext } from '@playwright/test';

// The worker and browser poll on independent schedules. This deadline spans multiple sweeps;
// it is not part of the interactive acknowledgement or completion budget.
export const backgroundTimeout = 20_000;

export async function waitForBackgroundStatus(
  request: APIRequestContext,
  path: string,
  field: 'status' | 'settlementStatus',
  expected: string,
): Promise<void> {
  await expect
    .poll(
      async () => {
        const response = await request.get(path, { timeout: 5_000 });
        if (!response.ok()) return `HTTP ${response.status()}`;
        const state = (await response.json()) as Record<string, unknown>;
        return state[field];
      },
      { timeout: backgroundTimeout, intervals: [250, 500, 1000], message: `${path} reached ${expected}` },
    )
    .toBe(expected);
}
