import { defineConfig, devices } from '@playwright/test';

/**
 * Browser tests for onboarding, profile privacy and keyboard use. They need the
 * API on http://localhost:5080 with a migrated database (see e2e/README.md);
 * each test registers its own throwaway members, so no seed is required.
 * `ng serve` is started here unless CIRCLESHIFT_WEB_URL points at a running app.
 */
const externalWeb = process.env['CIRCLESHIFT_WEB_URL'];
const baseURL = externalWeb ?? 'http://localhost:4200';

export default defineConfig({
  testDir: './e2e',
  fullyParallel: false,
  workers: 1,
  forbidOnly: Boolean(process.env['CI']),
  reporter: process.env['CI'] ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL,
    trace: 'retain-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: externalWeb
    ? undefined
    : {
        command: 'pnpm start',
        url: baseURL,
        reuseExistingServer: !process.env['CI'],
        timeout: 120_000,
      },
});
