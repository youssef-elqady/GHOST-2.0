import { defineConfig } from '@playwright/test'

// The desktop shell is verified on a real Windows runner: the app is launched by Playwright, not by a browser.
export default defineConfig({
  testDir: './test',
  timeout: 180_000,
  fullyParallel: false,
  workers: 1,
  reporter: [['list']],
  use: { trace: 'off', screenshot: 'off' },
})
