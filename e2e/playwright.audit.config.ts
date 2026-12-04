import { defineConfig } from '@playwright/test'

// The audit runs HTTP only (no browser pages), so no browser binary is needed.
// Two files, two steps in the workflow, one shared configuration.
export default defineConfig({
  testDir: './audit',
  timeout: 50 * 60_000,
  globalTimeout: 85 * 60_000,
  retries: 0,
  workers: 1,
  fullyParallel: false,
  reporter: [['list']],
  use: { actionTimeout: 30_000 },
})
