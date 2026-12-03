import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: './tests',
  timeout: 60_000,
  globalTimeout: 45 * 60_000, // zz15 proves the timed at-limit flow with two real 5-minute waits; the suite needs ~38 min
  retries: 0,
  workers: 1,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: { actionTimeout: 20_000, baseURL: process.env.E2E_WEB_URL ?? 'http://localhost:3000', trace: 'retain-on-failure', screenshot: 'on' },
})
