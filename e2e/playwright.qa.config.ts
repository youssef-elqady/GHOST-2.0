import { defineConfig } from '@playwright/test'

/**
 * The deep QA expansion: inventory, control audit, state matrix, role checks and screen-to-database parity.
 *
 * Separate from playwright.config.ts on purpose. The gating browser suite (71 tests, e2e-browser.yml) walks ./tests and
 * is the build's gate; this one walks ./qa and is an audit, so it may not slow that gate down or change its result. Its
 * own workflow (qa-ui-expansion.yml) runs it against a throwaway SQL Server, the same way the all-products deduction
 * workflow runs its own spec.
 *
 * workers: 1 because every spec here shares one database and one open shift; the control audit presses real controls,
 * which is not something to run beside another spec doing the same.
 */
export default defineConfig({
  testDir: './qa',
  timeout: 30 * 60_000,
  globalTimeout: 150 * 60_000,
  retries: 0,
  workers: 1,
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'qa-report' }]],
  use: {
    actionTimeout: 20_000,
    baseURL: process.env.E2E_WEB_URL ?? 'http://localhost:3000',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    viewport: { width: 1366, height: 768 },
  },
})
