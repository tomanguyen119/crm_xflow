import { defineConfig, devices } from '@playwright/test';

/**
 * E2E tests against a running frontend + real backend. global-setup.ts creates the records the tests need (customer,
 * project with tasks, portal account, discovery campaign) through the API, so any database with an admin account works.
 *   E2E_BASE_URL   frontend URL (default http://localhost:5173: `npm run dev`, or `npm run preview` on :4173, both proxy /api)
 *   E2E_API_URL    API base URL for the setup (default: E2E_BASE_URL, through the /api proxy)
 *   E2E_EMAIL / E2E_PASSWORD   an administrator (in CI the bootstrap admin); without them only the anonymous tests run
 */
export default defineConfig({
  testDir: '.',
  testMatch: /.*\.spec\.ts/,
  timeout: 60_000,
  retries: process.env.CI ? 1 : 0,
  workers: process.env.CI ? 2 : undefined,
  globalSetup: './global-setup.ts',
  outputDir: './test-results',
  reporter: process.env.CI ? [['list'], ['html', { outputFolder: './playwright-report', open: 'never' }]] : [['list']],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:5173',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    locale: 'vi-VN',
    timezoneId: 'Asia/Ho_Chi_Minh',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], deviceScaleFactor: 1 } }],
});
