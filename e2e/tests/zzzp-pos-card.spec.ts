import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// The drink card behind the counter (owner, 20:23): it must use most of the screen, never scroll sideways, and show the
// preparation as numbered steps. This spec also captures the screenshot the owner reviews.
test('the drink card uses the screen, does not scroll sideways and numbers the steps', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const staff = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken}`, 'X-GHOST-Request': '1' }
  // A drink with a recipe and preparation steps, so the card has both the table and the steps.
  const admin = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken}`, 'X-GHOST-Request': '1' }
  const ing = await (await request.post(`${API}/api/ingredients`, { headers: admin, data: { name: 'خامة بطاقة الاختبار', unit: 'مل' } })).json()
  const drink = await (await request.post(`${API}/api/products`, { headers: admin, data: { name: 'مشروب بطاقة الاختبار', category: 'مشروبات', unit: 'كوب', salePrice: 25 } })).json()
  await request.put(`${API}/api/products/${drink.id}/recipe/${ing.id}`, { headers: admin, data: { quantity: 150 } })
  await request.put(`${API}/api/products/${drink.id}/prep-steps`, { headers: admin, data: { prepSteps: 'الخطوات:\n1. حط ١٥٠ مل لبن في الخلاط.\n2. ضيف ١٠ جم سكر حسب الرغبة.\n3. اضرب وقدّم في كوب بلاستيك.' } })

  const { ctx, page } = await staffPage(browser) as { ctx: { close: () => Promise<void> }; page: import('@playwright/test').Page }
  try {
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await page.getByLabel('بحث عن منتج أو باركود').fill('مشروب بطاقة الاختبار')
    await page.waitForTimeout(800)
    await page.getByTestId('pos-card-info').first().click()
    const dialog = page.getByRole('dialog')
    await expect(dialog).toBeVisible()
    await expect(page.getByTestId('product-card-ingredients')).toContainText('خامة بطاقة الاختبار')
    // Numbered steps, one action per step.
    const steps = page.getByTestId('prep-steps').locator('li')
    await expect(steps).toHaveCount(3)
    // Most of the screen, and no sideways scrolling anywhere inside the dialog.
    const box = await dialog.boundingBox()
    expect(box?.width ?? 0, 'the card is wide').toBeGreaterThan(700)
    const overflow = await dialog.evaluate((el) => el.scrollWidth - el.clientWidth)
    expect(overflow, 'no horizontal scrolling in the card').toBeLessThanOrEqual(2)
    const tableOverflow = await page.getByTestId('product-card-ingredients').evaluate((el) => el.scrollWidth - el.clientWidth)
    expect(tableOverflow, 'the ingredient table does not clip').toBeLessThanOrEqual(2)
    await settle(page)
    await page.screenshot({ path: 'test-results/product-card-dialog.png', fullPage: true })
  } finally { await ctx.close() }
})
