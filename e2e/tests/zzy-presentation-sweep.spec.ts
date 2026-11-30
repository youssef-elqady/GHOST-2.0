import { expect, test } from '@playwright/test'
import { adminPage, staffPage, settle } from './support/helpers'

// Read-only sweep after the seeded sales/session flows, against the real API + SQL Server.
test('seeded presentation: overview, analytics, sales, reports and staff screens', async ({ browser }) => {
  test.setTimeout(180_000)
  const { ctx, page } = await adminPage(browser)
  const errors: string[] = []
  page.on('pageerror', (e) => errors.push(e.message))
  for (const route of ['', '/analytics', '/sales', '/reports']) {
    await page.goto('/admin' + route)
    await settle(page)
    await expect(page.getByRole('heading', { level: 1 }).first()).toBeVisible()
    await page.screenshot({ path: `test-results/seeded-final-${route.slice(1) || 'overview'}.png`, fullPage: true })
  }
  await page.setViewportSize({ width: 430, height: 932 })
  await page.evaluate(() => localStorage.setItem('ghost-admin-theme', 'dark'))
  await page.reload(); await settle(page)
  await page.screenshot({ path: 'test-results/seeded-final-reports-mobile-dark.png', fullPage: true })
  expect(errors).toEqual([])
  await ctx.close()
  const staff = await staffPage(browser)
  for (const name of ['الأجهزة والجلسات', 'الطلبات والمنتجات', 'الفواتير والمدفوعات']) {
    await staff.page.getByRole('button', { name: new RegExp(name) }).first().click()
    await settle(staff.page)
    await staff.page.screenshot({ path: `test-results/seeded-final-staff-${name === 'الأجهزة والجلسات' ? 'devices' : name === 'الطلبات والمنتجات' ? 'pos' : 'invoices'}.png`, fullPage: true })
  }
  await staff.ctx.close()
})
