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
      // The page's own title is not always on screen: at 1280 the POS view hides its .page-heading (globals.css:1262) and
      // keeps the title in the breadcrumb. So the guarantee is the breadcrumb naming this tab, plus one element that only
      // this screen renders - not a loose "some heading is visible", which the pinned attendance card satisfied on its own.
      await expect(page.locator('.breadcrumbs strong').first(), `${tab} names itself in the breadcrumb`).toHaveText(tab)
      const anchor = tab === 'الطلبات والمنتجات'
        ? page.getByLabel('بحث عن منتج أو باركود')
        : page.locator('.page-heading h1', { hasText: tab === 'شيفتي' ? 'الشيفت الحالي' : 'سجل نشاطي' })
      await expect(anchor.first(), `${tab} rendered its own screen`).toBeVisible()
      expect(errors, `${tab} had no failing request or script error`).toEqual([])
    }
  } finally { await ctx.close() }
})
