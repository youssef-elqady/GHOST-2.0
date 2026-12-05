import { test, expect } from '@playwright/test'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

/*
 * The waiting screen is the only thing a cashier sees when the API is down (reviewer #2, 4 Dec 2026). It was broken in
 * 3a21448 - `function paintAttempts()` lost its body and node --check failed - so the screen was inert: no retry, no
 * close, no auto retry. These tests load the real offline.html with a stub bridge and exercise all three, plus the
 * "database needs updating" answer the shell passes in when /health/ready reported migrationsApplied:false.
 *
 * The screen also showed the cashier `http://localhost:3000/admin`, `http://127.0.0.1:5153/health/ready` and
 * "محاولة رقم N" (Youssef, 5 Dec 2026). Those moved into a collapsed "تفاصيل" block that only the admin screen reveals,
 * so the plain view is asserted here to hold no address and no attempt count.
 */

const OFFLINE = pathToFileURL(path.join(__dirname, '..', 'renderer', 'offline.html')).href
const TARGET = 'http://localhost:3000/admin'
const API = 'http://127.0.0.1:5153/health/ready'

type OpenOptions = { role?: 'staff' | 'admin'; schema?: 'ok' | 'behind' }

async function open(page: import('@playwright/test').Page, options: OpenOptions = {}) {
  const { role = 'staff', schema = 'ok' } = options
  await page.addInitScript(() => {
    ;(window as unknown as { ghostCalls: string[] }).ghostCalls = []
    ;(window as unknown as { ghostDesktop: unknown }).ghostDesktop = {
      retry: () => { (window as unknown as { ghostCalls: string[] }).ghostCalls.push('retry'); return Promise.resolve() },
      closeWindow: () => { (window as unknown as { ghostCalls: string[] }).ghostCalls.push('close') },
    }
  })
  await page.goto(`${OFFLINE}?role=${role}&target=${encodeURIComponent(TARGET)}&api=${encodeURIComponent(API)}&schema=${schema}`)
}

test('the waiting screen runs, retries and closes', async ({ page }) => {
  const errors: string[] = []
  page.on('pageerror', (e) => errors.push(e.message))
  await open(page, { role: 'staff' })
  await expect(page.locator('#role-name')).toHaveText('شاشة الموظف')
  await expect(page.locator('#hint')).toHaveText('الشاشة هتفتح لوحدها، مفيش داعي تعمل حاجة.')

  await page.locator('#retry').click()
  await expect(page.locator('#detail-attempts')).toHaveText('1')
  await page.locator('#close').click()

  const calls = await page.evaluate(() => (window as unknown as { ghostCalls: string[] }).ghostCalls)
  expect(calls).toEqual(['retry', 'close'])
  expect(errors).toEqual([])
})

test('the cashier sees no address and no attempt count', async ({ page }) => {
  await open(page, { role: 'staff' })
  await expect(page.locator('#retry')).toBeVisible()
  await page.locator('#retry').click()
  await expect(page.locator('#detail-attempts')).toHaveText('1')

  await expect(page.locator('#details')).toBeHidden()
  const seen = await page.locator('body').innerText()
  expect(seen).not.toContain('http://')
  expect(seen).not.toContain('https://')
  expect(seen).not.toContain('localhost')
  expect(seen).not.toContain('127.0.0.1')
  expect(seen).not.toContain('محاولة رقم')
  expect(seen).not.toContain('عدد المحاولات')
})

test('the admin gets the addresses, collapsed, and can open them', async ({ page }) => {
  await open(page, { role: 'admin' })
  const details = page.locator('#details')
  await expect(details).toBeVisible()
  await expect(details).not.toHaveAttribute('open', '')

  const closed = await page.locator('body').innerText()
  expect(closed).not.toContain('http://')

  await page.locator('#details summary').click()
  const opened = await page.locator('#details').innerText()
  expect(opened).toContain(TARGET)
  expect(opened).toContain(API)
  expect(opened).toContain('عدد المحاولات')
})

test('it retries on its own every five seconds', async ({ page }) => {
  await page.clock.install()
  await open(page, { role: 'staff' })
  await page.clock.fastForward(6000)
  await expect.poll(() => page.evaluate(() => (window as unknown as { ghostCalls: string[] }).ghostCalls.filter((c) => c === 'retry').length)).toBeGreaterThan(0)
})

test('a schema that is behind says so instead of waiting forever', async ({ page }) => {
  await open(page, { role: 'staff', schema: 'behind' })
  await expect(page.locator('.waiting-card h1')).toHaveText('قاعدة البيانات محتاجة تحديث')
  await expect(page.locator('#hint')).toHaveText('بانتظار تحديث قاعدة البيانات')
})

test('a healthy API leaves the normal waiting message alone', async ({ page }) => {
  await open(page, { role: 'staff', schema: 'ok' })
  await expect(page.locator('.waiting-card h1')).not.toHaveText('قاعدة البيانات محتاجة تحديث')
})
