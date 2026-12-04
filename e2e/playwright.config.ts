import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: './tests',
  timeout: 60_000,
  // zz15 proves the timed at-limit flow with two real 5-minute waits. The suite needs about 45 minutes on a fast runner and
  // about 60 on a slow one (4 Dec 2026: a 45-minute cap stopped it at spec 56 of 71 with 55 passed), so the cap is 70.
  globalTimeout: 70 * 60_000,
  retries: 0,
  workers: 1,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: { actionTimeout: 20_000, baseURL: process.env.E2E_WEB_URL ?? 'http://localhost:3000', trace: 'retain-on-failure', screenshot: 'on' },
})
