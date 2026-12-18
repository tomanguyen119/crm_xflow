import { defineConfig, devices } from '@playwright/test';

/**
 * Smoke tests against a running frontend + live backend.
 *   E2E_BASE_URL   frontend URL (default http://localhost:5173, e.g. `npm run dev` with the API on :5080)
 *   E2E_EMAIL / E2E_PASSWORD   a staff account (admin recommended)
 *   E2E_PORTAL_EMAIL / E2E_PORTAL_PASSWORD   optional customer portal account
 */
export default defineConfig({
  testDir: '.',
  testMatch: /.*\.spec\.ts/,
  timeout: 60_000,
  retries: 0,
  reporter: [['list']],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:5173',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    locale: 'vi-VN',
    timezoneId: 'Asia/Ho_Chi_Minh',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], deviceScaleFactor: 1 } }],
});
