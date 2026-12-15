import { defineConfig } from '@playwright/test'

/**
 * The acceptance run for the staging environment: the same real API and the same real UI as the browser suite, but
 * read as one day at the venue, in order, with the money checked at every step.
 *
 * It is a separate config on purpose. The browser suite is a gate on a commit and runs two passes with its own order;
 * this one is started by hand and has to be readable as a story: a day opens, a sale happens, the numbers on the
 * reports match, and a cashier cannot reach what is not theirs. Sharing one config would tie the two orders together
 * and make a change to either one a risk to the other.
 */
export default defineConfig({
  testDir: './staging',
  // One worker and no retries: these are acceptance steps against one venue database, and a retry would hide the
  // second half of a failure - a step that only passes when run twice is not an accepted day.
  workers: 1,
  retries: 0,
  timeout: 180_000,
  globalTimeout: 45 * 60_000,
  reporter: [['list'], ['json', { outputFile: 'staging-results.json' }], ['html', { open: 'never', outputFolder: 'staging-report' }]],
  // The day opens once, in a setup project, and every step after it works on that day. Serial, no parallel files: a
  // venue does not run two days at once, and a step that needs the drawer needs the step before it to have finished.
  fullyParallel: false,
  projects: [
    { name: 'setup', testMatch: /global\.setup\.ts/ },
    { name: 'day', testMatch: /.*\.spec\.ts/, dependencies: ['setup'] },
  ],
  use: {
    actionTimeout: 20_000,
    baseURL: process.env.E2E_WEB_URL ?? 'http://localhost:3000',
    trace: process.env.STAGING_TRACE === 'on' ? 'on' : 'retain-on-failure',
    screenshot: 'on',
    video: 'off',
  },
})
