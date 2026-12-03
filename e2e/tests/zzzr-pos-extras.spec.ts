import { expect, test } from '@playwright/test'
import { API, openShiftWithDrawer, pw, settle, staffPage } from './support/helpers'

// The owner's add-on design: an extra is its own product in the إضافات category, and picking it on a drink's card puts
// it on the same invoice as its own line (so its own recipe takes the stock). This walks the real UI on a throwaway DB.
test('an add-on picked on the drink card becomes its own line on the same invoice', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}`, 'X-GHOST-Request': '1' }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  if ((await request.get(`${API}/api/shifts/current`, { headers: S })).status() === 404) await openShiftWithDrawer(request, S, A)

  const stamp = Date.now().toString().slice(-6)
  const drink = await (await request.post(`${API}/api/products`, { headers: A, data: { name: `مشروب إضافة ${stamp}`, category: 'مشروبات', unit: 'كوب', salePrice: 30, trackStock: false } })).json()
  const extra = await (await request.post(`${API}/api/products`, { headers: A, data: { name: `إضافة اختبار ${stamp}`, category: 'إضافات', unit: 'كوب', salePrice: 10, trackStock: false } })).json()
  expect(extra.id, 'the add-on product was created in the إضافات category').toBeTruthy()

  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await page.getByLabel('بحث عن منتج أو باركود').fill(drink.name)
    await page.waitForTimeout(800)
    await page.locator('button.pos-card').filter({ hasText: drink.name }).first().click()
    await expect(page.locator('.pos-line-name', { hasText: drink.name })).toHaveCount(1)
    await page.getByTestId('pos-card-info').first().click()
    const dialog = page.getByRole('dialog')
    await expect(dialog).toBeVisible()
    await expect(page.getByTestId('product-card-extras')).toBeVisible()
    await page.getByTestId(`add-extra-${extra.id}`).click()
    await expect(dialog).toBeHidden()

    // The extra is in the cart as its own line, next to the drink, on the same invoice.
    const extraLine = page.locator('.pos-line-name', { hasText: extra.name })
    await expect(extraLine).toHaveCount(1)
    await expect(extraLine).toContainText('10')
    const drinkLine = page.locator('.pos-line-name', { hasText: drink.name })
    await expect(drinkLine).toHaveCount(1)
    await settle(page)
    await page.screenshot({ path: 'test-results/pos-extras-in-cart.png', fullPage: true })
  } finally { await ctx.close() }
})
