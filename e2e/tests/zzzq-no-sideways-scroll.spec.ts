import { expect, test } from '@playwright/test'
import { adminPage, settle, staffPage } from './support/helpers'

// The owner (21:14): no page may scroll sideways on the venue's PC. He keeps finding them, so this checks every admin
// screen at the two common desktop widths and fails on any horizontal overflow, page-level or inside a card.
const ADMIN_ROUTES = [
  '/admin', '/admin/shifts', '/admin/collections', '/admin/cash-reconciliation', '/admin/sales', '/admin/sessions',
  '/admin/products', '/admin/catalog', '/admin/inventory', '/admin/suppliers', '/admin/expenses', '/admin/profit',
  '/admin/reports', '/admin/analytics', '/admin/attendance', '/admin/employees', '/admin/workers', '/admin/debts',
  '/admin/audit-logs', '/admin/devices', '/admin/settings', '/admin/special-prices', '/admin/tasks', '/admin/users-roles',
]
const WIDTHS = [1366, 1280]

/** Every visible element that is wider than its own box and lets you scroll to see the rest. */
async function sidewaysScrollers(page: import('@playwright/test').Page) {
  return page.evaluate(() => {
    const out: string[] = []
    const root = document.documentElement
    if (root.scrollWidth - root.clientWidth > 2) out.push(`الصفحة نفسها (${root.scrollWidth} > ${root.clientWidth})`)
    for (const el of Array.from(document.querySelectorAll<HTMLElement>('body *'))) {
      const style = getComputedStyle(el)
      if (!/auto|scroll/.test(style.overflowX)) continue
      if (el.clientWidth === 0 || el.scrollWidth - el.clientWidth <= 2) continue
      // The open-pages strip is horizontally scrollable by design (it holds every page the Admin has open, and the
      // active one is scrolled into view). It is not content hidden from the reader, so it is not an offender here.
      if (el.closest('.admin-tabbar-scroll')) continue
      const label = `${el.tagName.toLowerCase()}.${(el.className || '').toString().split(' ').filter(Boolean).slice(0, 2).join('.')}`
      out.push(`${label} (${el.scrollWidth} > ${el.clientWidth})`)
    }
    return out
  })
}

test('every admin page fits the screen at 1366 and 1280, with no sideways scrolling', async ({ browser }) => {
  test.setTimeout(300_000)
  const { ctx, page } = await adminPage(browser)
  try {
    for (const width of WIDTHS) {
      await page.setViewportSize({ width, height: 900 })
      for (const route of ADMIN_ROUTES) {
        await page.goto(route)
        await settle(page)
        const offenders = await sidewaysScrollers(page)
        expect(offenders, `${route} at ${width}px scrolls sideways`).toEqual([])
      }
    }
    // The screen he complained about, kept as evidence at the venue width.
    await page.setViewportSize({ width: 1366, height: 900 })
    await page.goto('/admin/shifts')
    await settle(page)
    await page.screenshot({ path: 'test-results/admin-shifts-no-scroll-1366.png', fullPage: true })
  } finally { await ctx.close() }
})

test('the staff screens fit the screen at 1366 and 1280, with no sideways scrolling', async ({ browser }) => {
  test.setTimeout(240_000)
  const { ctx, page } = await staffPage(browser)
  try {
    for (const width of WIDTHS) {
      await page.setViewportSize({ width, height: 900 })
      await page.goto('/')
      await settle(page)
      expect(await sidewaysScrollers(page), `staff home at ${width}px scrolls sideways`).toEqual([])
      for (const tab of ['الطلبات والمنتجات', 'شيفتي', 'سجل نشاطي']) {
        const button = page.getByRole('button', { name: new RegExp(tab) }).first()
        if (await button.count() === 0) continue
        await button.click()
        await settle(page)
        expect(await sidewaysScrollers(page), `${tab} at ${width}px scrolls sideways`).toEqual([])
      }
    }
  } finally { await ctx.close() }
})
