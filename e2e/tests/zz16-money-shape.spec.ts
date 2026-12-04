import { expect, test } from '@playwright/test'
import { adminPage, API, pw, settle, staffPage } from './support/helpers'

// Owner, 4 Dec 2026: a whole amount shows without the two zeros (100 ج.م) and a fraction keeps its two decimals
// (12.50 ج.م). Calculation stays at two decimals everywhere; this is display only. Real API, throwaway DB (CI only).
test('a whole amount drops the two zeros and a fraction keeps two decimals', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const tok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${tok}`, 'X-GHOST-Request': '1' }
  const stamp = Date.now().toString().slice(-6)
  const whole = `سعر صحيح ${stamp}`
  const fraction = `سعر كسر ${stamp}`
  for (const [name, salePrice] of [[whole, 25], [fraction, 12.5]] as [string, number][]) {
    const made = await request.post(`${API}/api/products`, { headers: admin, data: { name, category: 'مشروبات', unit: 'كوب', salePrice, trackStock: false } })
    expect(made.status(), `create ${name}`).toBeLessThan(300)
  }

  const { ctx, page } = await adminPage(browser)
  try {
    await page.goto('/admin/products')
    await settle(page)
    await page.getByLabel('بحث عن منتج').fill(stamp)
    await settle(page)
    const rateOf = (name: string) => page.locator('article.calm-device-row', { hasText: name }).first().locator('.calm-device-rate')
    await expect(rateOf(whole), 'a whole amount drops the two zeros').toHaveText('25 ج.م')
    await expect(rateOf(fraction), 'a fraction keeps two decimals').toHaveText('12.50 ج.م')
    await page.screenshot({ path: 'test-results/money-shape.png', fullPage: true })
  } finally { await ctx.close() }

  // The same shape on a staff screen, so admin and staff cannot drift apart.
  const staff = await staffPage(browser)
  try {
    await staff.page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(staff.page)
    await staff.page.getByLabel('بحث عن منتج أو باركود').fill(stamp)
    await staff.page.waitForTimeout(800)
    const total = staff.page.getByTestId('pos-pay').locator('.pos-total b').first()
    await staff.page.locator('button.pos-card').filter({ hasText: whole }).first().click()
    await expect(total, 'a whole amount on the staff screen drops the two zeros').toHaveText('25 ج.م')
    await staff.page.locator('button.pos-card').filter({ hasText: fraction }).first().click()
    await expect(total, 'a fraction on the staff screen keeps two decimals').toHaveText('37.50 ج.م')
    await staff.page.screenshot({ path: 'test-results/money-shape-staff.png', fullPage: true })
  } finally { await staff.ctx.close() }
})
