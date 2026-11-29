import { defineConfig } from '@playwright/test'

// Separate config: the long simulation never slows the normal browser run.
export default defineConfig({
  testDir: './sim',
  timeout: 25 * 60_000,
  globalTimeout: 30 * 60_000,
  retries: 0,
  workers: 1,
  reporter: [['list']],
  use: { actionTimeout: 20_000, baseURL: process.env.E2E_WEB_URL ?? 'http://localhost:3000', screenshot: 'off' },
})
