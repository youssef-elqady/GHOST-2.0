import { defineConfig } from '@playwright/test'

// The UI capture instrument: a real build, the real API, a throwaway SQL Server, and one deterministic seed per
// page. It lives outside ./tests so the browser suite never picks it up and so a capture run can never change the
// suite's own state. BEFORE and AFTER for a page must come from this file and ui-capture/ unchanged.
export default defineConfig({
  testDir: './ui-capture',
  timeout: 180_000,
  retries: 0,
  workers: 1,
  reporter: [['list']],
  use: {
    baseURL: process.env.E2E_WEB_URL ?? 'http://localhost:3000',
    screenshot: 'off',
    trace: 'off',
    viewport: { width: 1920, height: 1080 },
  },
})
