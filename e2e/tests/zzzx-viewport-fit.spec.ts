import { expect, test, type Page } from '@playwright/test'
import { adminPage, settle } from './support/helpers'

// The owner's rule (5 Dec 2026, after a client-ready build showed it): every screen must fit
// the window it opens in. No sideways scrolling of the page, no form or button below an edge
// that cannot be reached, no menu drawn outside the window.
//
// The widths are the real CSS viewports, not the screen sizes: a 1366x768 laptop at 125%
// Windows scaling shows a 1093x614 page, and 1920x1080 at 150% shows 1280x720. That gap is
// why the old 1366/1280 check passed while the installed build clipped its content.
const WIDTHS = [
  { width: 1366, height: 768 }, // 1366x768 at 100%
  { width: 1280, height: 720 }, // 1920x1080 at 150%
  { width: 1093, height: 614 }, // 1366x768 at 125%
  { width: 1024, height: 576 }, // 1280x720 at 125%
]
const ADMIN_ROUTES = [
  '/admin', '/admin/analytics', '/admin/attendance', '/admin/audit-logs', '/admin/cash-reconciliation', '/admin/catalog',
  '/admin/collections', '/admin/debts', '/admin/devices', '/admin/employees', '/admin/expenses', '/admin/ingredients',
  '/admin/inventory', '/admin/products', '/admin/profit', '/admin/reports', '/admin/sales', '/admin/sessions',
  '/admin/settings', '/admin/shifts', '/admin/special-prices', '/admin/suppliers', '/admin/tasks', '/admin/users-roles',
  '/admin/workers',
]
// A table wider than its card is allowed to scroll inside the card (that is the container's job).
// Anything else sticking out of the window is a defect.
const SCROLLERS = '.admin-table-scroll, .record-table-wrap, .admin-tabbar-scroll, .admin-tab-menu'

async function outsideViewport(page: Page) {
  return page.evaluate((scrollers) => {
    const vw = document.documentElement.clientWidth
    const bad: string[] = []
    for (const el of Array.from(document.querySelectorAll<HTMLElement>('body *'))) {
      const box = el.getBoundingClientRect()
      if (!box.width && !box.height) continue
      if (el.closest(scrollers)) continue
      if (el.closest('.ghost-backdrop, .ghost-glow, .sr-only, [aria-hidden="true"]')) continue
      const style = getComputedStyle(el)
      if (style.visibility === 'hidden' || style.display === 'none') continue
      // The off-canvas sidebar below 900px is deliberately parked outside the window until it is opened.
      if (el.closest('.admin-sidebar') && style.position === 'fixed') continue
      if (box.left < -1 || box.right > vw + 1) bad.push(`${el.tagName.toLowerCase()}.${String(el.className).split(/\s+/).slice(0, 2).join('.')} [${Math.round(box.left)}..${Math.round(box.right)}] of ${vw}`)
    }
    return bad.slice(0, 8)
  }, SCROLLERS)
}

test('every admin screen fits the window, with no sideways scrolling of the page', async ({ browser }) => {
  test.setTimeout(600_000)
  const { ctx, page } = await adminPage(browser)
  try {
    for (const size of WIDTHS) {
      await page.setViewportSize(size)
      for (const route of ADMIN_ROUTES) {
        await page.goto(route)
        await settle(page)
        const sideways = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
        expect(sideways, `${route} at ${size.width}x${size.height} scrolls the page sideways by ${sideways}px`).toBeLessThanOrEqual(1)
        expect(await outsideViewport(page), `${route} at ${size.width}x${size.height} draws content outside the window`).toEqual([])
      }
    }
  } finally { await ctx.close() }
})

test('the open-pages strip and its menu never widen the page, however many tabs are open', async ({ browser }) => {
  test.setTimeout(240_000)
  const { ctx, page } = await adminPage(browser)
  try {
    for (const size of [{ width: 1366, height: 768 }, { width: 1024, height: 576 }]) {
      await page.setViewportSize(size)
      await page.goto('/admin')
      await settle(page)
      const labels = ['المنتجات', 'المخزون', 'الموردون', 'المبيعات والفواتير', 'الديون', 'الشيفتات', 'الأرباح', 'التقارير', 'سجل التدقيق']
      for (const label of labels) {
        const open = page.getByRole('button', { name: 'فتح صفحة في تبويب جديد' })
        if (await open.count() === 0) break
        await open.click()
        await page.locator('.admin-tab-menu a', { hasText: label }).first().click()
        await settle(page)
      }
      const tabs = await page.locator('.admin-tab').count()
      expect(tabs, 'the strip keeps the pages that were opened').toBeGreaterThan(1)
      const sideways = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
      expect(sideways, `the strip widens the page at ${size.width}px with ${tabs} tabs open`).toBeLessThanOrEqual(1)
      // The strip itself may scroll; it must not be cut off without a way to reach the other tabs.
      const strip = await page.evaluate(() => {
        const el = document.querySelector('.admin-tabbar-scroll') as HTMLElement | null
        return el ? { scroll: el.scrollWidth, client: el.clientWidth, overflowX: getComputedStyle(el).overflowX } : null
      })
      if (strip && strip.scroll > strip.client) expect(strip.overflowX, 'an overflowing strip scrolls inside itself').toMatch(/auto|scroll/)
      // The + menu opens inside the window, not off its edge.
      await page.getByRole('button', { name: 'فتح صفحة في تبويب جديد' }).click()
      const menu = await page.locator('.admin-tab-menu').boundingBox()
      const vw = size.width
      expect(menu, 'the + menu is drawn').not.toBeNull()
      expect(menu!.x, `the + menu starts at ${Math.round(menu!.x)}px, outside a ${vw}px window`).toBeGreaterThanOrEqual(0)
      expect(menu!.x + menu!.width, `the + menu ends at ${Math.round(menu!.x + menu!.width)}px, outside a ${vw}px window`).toBeLessThanOrEqual(vw + 1)
    }
  } finally { await ctx.close() }
})

test('a detail view scrolls the whole screen, so its last field and its save button can be reached', async ({ browser }) => {
  test.setTimeout(240_000)
  const { ctx, page } = await adminPage(browser)
  try {
    for (const size of [{ width: 1366, height: 768 }, { width: 1024, height: 576 }]) {
      await page.setViewportSize(size)
      await page.goto('/admin/products')
      await settle(page)
      const details = page.getByRole('button', { name: 'تفاصيل' }).first()
      if (await details.count() === 0) test.skip(true, 'no product on this database to open')
      await details.click()
      await settle(page)
      const priceButton = page.getByRole('button', { name: 'السعر', exact: true }).first()
      if (await priceButton.count() > 0) { await priceButton.click(); await settle(page) }
      // The overlay is the scroll container; the reason field and the save button are reachable.
      const reason = page.locator('.drawer input[aria-label^="سبب تغيير سعر"]').first()
      if (await reason.count() > 0) {
        await reason.scrollIntoViewIfNeeded()
        await expect(reason, `the reason field is reachable at ${size.width}x${size.height}`).toBeInViewport()
      }
      const save = page.locator('.drawer button').filter({ hasText: 'حفظ' }).last()
      if (await save.count() > 0) {
        await save.scrollIntoViewIfNeeded()
        await expect(save, `the save button is reachable at ${size.width}x${size.height}`).toBeInViewport()
      }
      // Nothing in the detail view may sit outside the window.
      expect(await outsideViewport(page), `the detail view at ${size.width}x${size.height} draws content outside the window`).toEqual([])
      await page.getByRole('button', { name: 'رجوع' }).first().click()
      await settle(page)
    }
  } finally { await ctx.close() }
})
