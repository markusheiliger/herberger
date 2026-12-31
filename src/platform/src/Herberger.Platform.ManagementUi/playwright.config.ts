import { defineConfig } from '@playwright/test';
import { baseURL } from './e2e/environment';

// The Platform, its containers and the seeded members are started once by e2e/global-setup.ts; the tests share
// them, so they run one at a time.
export default defineConfig({
  testDir: './e2e',
  globalSetup: './e2e/global-setup.ts',
  globalTeardown: './e2e/global-teardown.ts',
  timeout: 60_000,
  retries: 0,
  workers: 1,
  fullyParallel: false,
  use: {
    baseURL,
    ignoreHTTPSErrors: true,
  },
});
