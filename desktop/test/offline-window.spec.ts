import { test, expect } from '@playwright/test'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

/*
 * The waiting screen is the only thing a cashier sees when the API is down (reviewer #2, 4 Dec 2026). It was broken in
 * 3a21448 - `function paintAttempts()` lost its body and node --check failed - so the screen was inert: no retry, no
 * close, no auto retry. These tests load the real offline.html with a stub bridge and exercise all three, plus the
 * "database needs updating" answer the shell passes in when /health/ready reported migrationsApplied:false.
 */

const OFFLINE = pathToFileURL(path.join(__dirname, '..', 'renderer', 'offline.html')).href

async function open(page: import('@playwright/test').Page, schema: 'ok' | 'behind' = 'ok') {
  await page.addInitScript(() => {
    ;(window as unknown as { ghostCalls: string[] }).ghostCalls = []
    ;(window as unknown as { ghostDesktop: unknown }).ghostDesktop = {
      retry: () => { (window as unknown as { ghostCalls: string[] }).ghostCalls.push('retry'); return Promise.resolve() },
      closeWindow: () => { (window as unknown as { ghostCalls: string[] }).ghostCalls.push('close') },
    }
  })
  await page.goto(`${OFFLINE}?role=staff&target=http://localhost:3000&api=${encodeURIComponent('http://127.0.0.1:5153/health/ready')}&schema=${schema}`)
}

test('the waiting screen runs, retries and closes', async ({ page }) => {
  const errors: string[] = []
  page.on('pageerror', (e) => errors.push(e.message))
  await open(page, 'ok')
  await expect(page.locator('#role-name')).toHaveText('شاشة الموظف')
  await expect(page.locator('#attempt')).toHaveText('بيحاول تلقائيًا كل 5 ثواني')

  await page.locator('#retry').click()
  await expect(page.locator('#attempt')).toContainText('محاولة رقم 1')
  await page.locator('#close').click()

  const calls = await page.evaluate(() => (window as unknown as { ghostCalls: string[] }).ghostCalls)
  expect(calls).toEqual(['retry', 'close'])
  expect(errors).toEqual([])
})

test('it retries on its own every five seconds', async ({ page }) => {
  await page.clock.install()
  await open(page, 'ok')
  await page.clock.fastForward(6000)
  await expect.poll(() => page.evaluate(() => (window as unknown as { ghostCalls: string[] }).ghostCalls.filter((c) => c === 'retry').length)).toBeGreaterThan(0)
})

test('a schema that is behind says so instead of waiting forever', async ({ page }) => {
  await open(page, 'behind')
  await expect(page.locator('.waiting-card h1')).toHaveText('قاعدة البيانات محتاجة تحديث')
  await expect(page.locator('#attempt')).toHaveText('بانتظار تحديث قاعدة البيانات')
})

test('a healthy API leaves the normal waiting message alone', async ({ page }) => {
  await open(page, 'ok')
  await expect(page.locator('.waiting-card h1')).not.toHaveText('قاعدة البيانات محتاجة تحديث')
})
