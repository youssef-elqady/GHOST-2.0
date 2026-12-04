import { expect, test } from '@playwright/test'
import { adminPage, settle, staffPage } from './support/helpers'

// The owner's order (21:22): walk every admin and staff screen with real data, not just the ones I happen to remember.
// Each page must open, show a heading, throw no script error and answer no 500 from its own API calls.
const ADMIN_ROUTES = [
  '/admin', '/admin/shifts', '/admin/collections', '/admin/cash-reconciliation', '/admin/sales', '/admin/sessions',
  '/admin/products', '/admin/catalog', '/admin/inventory', '/admin/suppliers', '/admin/expenses', '/admin/profit',
  '/admin/reports', '/admin/analytics', '/admin/attendance', '/admin/employees', '/admin/workers', '/admin/debts',
  '/admin/audit-logs', '/admin/devices', '/admin/settings', '/admin/special-prices', '/admin/tasks', '/admin/users-roles',
]

test('every admin screen opens with a heading, no script error and no failing request of its own', async ({ browser }) => {
  test.setTimeout(420_000)
  const { ctx, page } = await adminPage(browser)
  const errors: string[] = []
  page.on('pageerror', (e) => errors.push(`script: ${e.message}`))
  page.on('response', (r) => {
    if (r.status() >= 500 && r.url().includes('/api/')) errors.push(`${r.status()} ${new URL(r.url()).pathname}`)
  })
  try {
    for (const route of ADMIN_ROUTES) {
      errors.length = 0
      await page.goto(route)
      await settle(page)
      await expect(page.locator('h1, h2').first(), `${route} shows a heading`).toBeVisible()
      const body = await page.locator('body').innerText()
      expect(body, `${route} did not fail to load`).not.toContain('تعذر تحميل')
      expect(errors, `${route} had no failing request or script error`).toEqual([])
    }
  } finally { await ctx.close() }
})

test('every staff screen opens with a heading, no script error and no failing request of its own', async ({ browser }) => {
  test.setTimeout(240_000)
  const { ctx, page } = await staffPage(browser)
  const errors: string[] = []
  page.on('pageerror', (e) => errors.push(`script: ${e.message}`))
  page.on('response', (r) => { if (r.status() >= 500 && r.url().includes('/api/')) errors.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  try {
    for (const tab of ['الطلبات والمنتجات', 'شيفتي', 'سجل نشاطي']) {
      errors.length = 0
      const button = page.getByRole('button', { name: new RegExp(tab) }).first()
      if (await button.count() === 0) continue
      await button.click()
      await settle(page)
      // Visible headings only: the pinned attendance card keeps an h2 in the DOM on screens where the product hides it
      // (the POS view), and taking the first h1/h2 in the DOM matched that hidden heading instead of the page's own.
      await expect(page.locator('h1:visible, h2:visible').first(), `${tab} shows a heading`).toBeVisible()
      expect(errors, `${tab} had no failing request or script error`).toEqual([])
    }
  } finally { await ctx.close() }
})
