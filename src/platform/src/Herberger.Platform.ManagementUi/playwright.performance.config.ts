import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './performance',
  timeout: 300_000,
  workers: 1,
  retries: 0,
  use: {
    channel: 'chromium',
    baseURL: process.env.HERBERGER_URL,
    ignoreHTTPSErrors: process.env.HERBERGER_INSECURE_TLS === 'true',
  },
});
