import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// His 21:57 screenshot: the cart card was squeezed into a small box with its own scrollbar, the lines and the total were
// not visible at all. The cart has to be a real working area at the two sizes he uses, with one item and with ten.
const sizes = [{ width: 1366, height: 768 }, { width: 1280, height: 720 }]

for (const size of sizes) {
  test(`the cart is a roomy area with a visible total and pay button at ${size.width}x${size.height}`, async ({ browser, request }) => {
    test.setTimeout(180_000)
    const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
    const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
    const names: string[] = []
    for (let i = 1; i <= 10; i++) {
      const name = `سلة تخطيط ${String(i).padStart(2, '0')}`
      await request.post(`${API}/api/products`, { headers: admin, data: { name, category: 'مشروبات', unit: 'كوب', salePrice: 25, trackStock: false } })
      names.push(name)
    }

    const { ctx, page } = await staffPage(browser) as { ctx: { close: () => Promise<void> }; page: import('@playwright/test').Page }
    try {
      await page.setViewportSize(size)
      await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
      await page.getByLabel('بحث عن منتج أو باركود').fill('سلة تخطيط')
      await page.waitForTimeout(800)

      const lines = page.getByTestId('pos-cart-lines')
      const pay = page.getByTestId('pos-pay')
      const total = pay.locator('.pos-total').first()
      const payButton = pay.getByRole('button', { name: /تأكيد البيع/ })

      // One item: the cart region is tall, nothing scrolls inside it, and the total and the pay button are on screen.
      await page.locator('button.pos-card').filter({ hasText: names[0] }).first().click()
      await expect(lines.locator('.pos-line')).toHaveCount(1)
      expect((await lines.boundingBox())?.height ?? 0, 'the cart lines region is roomy with one item').toBeGreaterThanOrEqual(160)
      expect(await lines.evaluate((el) => el.scrollHeight - el.clientHeight), 'one item does not scroll the cart').toBeLessThanOrEqual(2)
      expect(await lines.evaluate((el) => el.scrollWidth - el.clientWidth), 'the cart never scrolls sideways').toBeLessThanOrEqual(2)
      await expect(total).toContainText('25')
      const totalBox = await total.boundingBox()
      expect((totalBox?.y ?? 1e9) + (totalBox?.height ?? 0), 'the total is inside the screen').toBeLessThanOrEqual(size.height)
      // The column has the width I chose: 400px on the bigger laptop, 360px on the smaller one (3 Dec 23:25).
      const cartWidth = (await page.locator('.pos-cart').first().boundingBox())?.width ?? 0
      expect(cartWidth, `the cart column is ${size.width >= 1280 ? 400 : 360}px wide`).toBeGreaterThanOrEqual(size.width >= 1280 ? 395 : 355)
      expect(cartWidth, 'the cart column is not wider than the plan').toBeLessThanOrEqual(size.width >= 1280 ? 405 : 365)
      await expect(payButton).toBeVisible()
      const buttonBox = await payButton.boundingBox()
      expect((buttonBox?.y ?? 1e9) + (buttonBox?.height ?? 0), 'the pay button is inside the screen').toBeLessThanOrEqual(size.height)

      // Ten items: the lines scroll inside their own roomy region, the total and the pay button stay where they were.
      for (const name of names.slice(1)) await page.locator('button.pos-card').filter({ hasText: name }).first().click()
      await expect(lines.locator('.pos-line')).toHaveCount(10)
      expect((await lines.boundingBox())?.height ?? 0, 'the cart keeps its room with ten items').toBeGreaterThanOrEqual(160)
      expect(await lines.evaluate((el) => el.scrollHeight - el.clientHeight), 'ten items scroll inside the cart').toBeGreaterThan(0)
      await expect(total).toContainText('250')
      const totalBox2 = await total.boundingBox()
      expect((totalBox2?.y ?? 1e9) + (totalBox2?.height ?? 0), 'the total stays on screen with ten items').toBeLessThanOrEqual(size.height)
      const buttonBox2 = await payButton.boundingBox()
      expect((buttonBox2?.y ?? 1e9) + (buttonBox2?.height ?? 0), 'the pay button stays on screen with ten items').toBeLessThanOrEqual(size.height)

      // No nested scrollbars: the payment card never scrolls on its own, and the page itself has no sideways scroll.
      expect(await pay.evaluate((el) => el.scrollHeight - el.clientHeight), 'the payment card has no inner scrollbar').toBeLessThanOrEqual(2)
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth), 'no sideways scroll on the page').toBeLessThanOrEqual(2)

      await settle(page)
      await page.screenshot({ path: `test-results/pos-cart-${size.width}x${size.height}.png`, fullPage: false })
    } finally { await ctx.close() }
  })
}
