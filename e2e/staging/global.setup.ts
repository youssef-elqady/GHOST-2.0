import { writeFileSync } from 'node:fs'
import { test as setup } from '@playwright/test'
import { openTheDay } from './support/day'

/**
 * The venue opens once. Everything the acceptance run checks afterwards belongs to this one day and this one drawer,
 * so the day is opened here rather than inside each step.
 */
setup('the venue opens: one business day, one shift, one drawer', async ({ request }) => {
  // The movements the close step adds up are recorded as they happen. The file starts empty, so a stale one from an
  // earlier run on this machine cannot quietly change what the drawer is supposed to hold.
  writeFileSync('staging-day.jsonl', '')
  await openTheDay(request)
})
