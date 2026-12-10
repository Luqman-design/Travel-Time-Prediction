import { defineConfig } from '@playwright/test';

if (!process.env.E2E_BASE_URL || !process.env.E2E_API_URL) {
  throw new Error('E2E NOT RUN: use ./scripts/test.sh e2e, or set E2E_BASE_URL and E2E_API_URL to the isolated test services.');
}

export default defineConfig({
  testDir: './e2e',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 45_000,
  reporter: 'list',
  use: {
    baseURL: process.env.E2E_BASE_URL,
    browserName: 'chromium',
    viewport: { width: 1400, height: 900 },
    serviceWorkers: 'block',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
});
