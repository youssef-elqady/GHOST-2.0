import { expect, test } from '@playwright/test'
import { adminPage } from './support/helpers'

// Owner, 6 Dec 2026: the admin bell's panel must open fully inside the screen, in Arabic right-to-left, at 1366 and 1280, with the
// panel full of items. It used to open toward the left edge and was cut off (about 237 px outside the screen).
//
// This is the real app, real login, real bell and real stylesheet. Only the list of alerts is replaced with eight long items, so the
// panel is full whatever the throwaway database holds; the page, the bell and the panel are not mocked. Screenshots are saved per width.
// Tagged @closes-shift so it runs in the serial pass; it changes nothing on the server.
const longItems = Array.from({ length: 8 }, (_, i) => ({
  type: 'CashShortage', severity: 'Warning', occurredAt: new Date(Date.now() - i * 60_000).toISOString(), entityType: 'Shift',
  entityId: `00000000-0000-0000-0000-00000000000${i + 1}`, staffUserId: null, staffName: `كاشير رقم ${i + 1} باسم طويل شوية عشان نشوف التفاف السطر`, amount: 100 + i, threshold: 50, detail: null,
}))

for (const width of [1366, 1280]) {
  test(`@closes-shift the admin bell panel opens fully inside a ${width}px screen, full of items`, async ({ browser }) => {
    const { ctx, page } = await adminPage(browser)
    try {
      await page.setViewportSize({ width, height: 768 })
      await page.route('**/api/alerts**', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(longItems) }))
      await page.reload()
      await page.waitForURL(/\/admin$/)
      expect(await page.evaluate(() => document.documentElement.dir || document.body.closest('[dir]')?.getAttribute('dir'))).toBe('rtl')
      await page.getByTestId('admin-bell').click()
      const panel = page.getByRole('dialog', { name: 'التنبيهات' })
      await expect(panel).toBeVisible()
      await expect(panel.locator('li')).toHaveCount(8)
      const box = await panel.boundingBox()
      const viewport = page.viewportSize()!
      expect(box, 'the panel has a box').not.toBeNull()
      expect(box!.x, `panel left edge ${box!.x} is inside the screen`).toBeGreaterThanOrEqual(0)
      expect(box!.y, 'panel top is inside the screen').toBeGreaterThanOrEqual(0)
      expect(box!.x + box!.width, `panel right edge ${box!.x + box!.width} is inside ${viewport.width}`).toBeLessThanOrEqual(viewport.width)
      expect(box!.y + box!.height, `panel bottom ${box!.y + box!.height} is inside ${viewport.height}`).toBeLessThanOrEqual(viewport.height)
      const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth)
      expect(scrollWidth, 'opening the panel adds no sideways scroll').toBeLessThanOrEqual(viewport.width)
      await page.screenshot({ path: `test-results/zzzf-admin-bell-panel-${width}.png`, fullPage: false })
      await test.info().attach(`admin-bell-panel-${width}`, { path: `test-results/zzzf-admin-bell-panel-${width}.png`, contentType: 'image/png' })
    } finally {
      await ctx.close()
    }
  })
}
