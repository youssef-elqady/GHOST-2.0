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
  // The shape every product now has (owner, 4 Dec 2026): quantities, serving kit, then numbered steps.
  await request.put(`${API}/api/products/${drink.id}/prep-steps`, { headers: admin, data: { prepSteps: 'المقادير لكوب واحد:\n- 150 مل خامة بطاقة الاختبار\n- 10 جم سكر\nالتقديم: كوب بلاستيك بارد، غطاء كوب، شاليمو\n\nالخطوات:\n1. حط 150 مل خامة بطاقة الاختبار في الخلاط.\n2. ضيف 10 جم سكر حسب الرغبة.\n3. اضرب وقدّم في كوب بلاستيك.' } })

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
    // Three sections, quantities scannable, serving kit quiet (owner, 4 Dec 00:22).
    await expect(page.getByTestId('prep-ingredients').locator('li')).toHaveCount(2)
    await expect(page.getByTestId('prep-ingredients')).toContainText('150 مل')
    await expect(page.getByTestId('prep-serving').locator('li')).toHaveCount(3)
    const ingredientBox = await page.getByTestId('prep-ingredients').boundingBox()
    expect(ingredientBox?.height ?? 0, 'the ingredients read as a tidy block, not a wall of text').toBeLessThan(160)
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

// His 21:56 screenshot: in the dark theme the card scrolled sideways and the preparation text was nearly invisible.
// Same card, dark theme: no sideways scrolling anywhere inside it, and the preparation text must be readable.
test('the drink card in the dark theme does not scroll sideways and its preparation text is readable', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
  const ing = await (await request.post(`${API}/api/ingredients`, { headers: admin, data: { name: 'خامة بطاقة داكنة', unit: 'مل' } })).json()
  const drink = await (await request.post(`${API}/api/products`, { headers: admin, data: { name: 'مشروب بطاقة داكنة', category: 'مشروبات', unit: 'كوب', salePrice: 25 } })).json()
  await request.put(`${API}/api/products/${drink.id}/recipe/${ing.id}`, { headers: admin, data: { quantity: 150 } })
  // Same three-section shape as every real product, so the dark screenshot proves the same card the owner sees.
  await request.put(`${API}/api/products/${drink.id}/prep-steps`, { headers: admin, data: { prepSteps: 'المقادير لكوب واحد:\n- 150 مل خامة بطاقة داكنة\n- 3 جم نسكافيه\nالتقديم: كوب بارد، غطاء كوب، شاليمو\n\nالخطوات:\n1. حط 150 مل خامة بطاقة داكنة في الكنكة.\n2. ضيف 3 جم نسكافيه وقلّب.\n3. قدمه في كوب بارد.' } })

  const { ctx, page } = await staffPage(browser, 'dark') as { ctx: { close: () => Promise<void> }; page: import('@playwright/test').Page }
  try {
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await page.getByLabel('بحث عن منتج أو باركود').fill('مشروب بطاقة داكنة')
    await page.waitForTimeout(800)
    await page.getByTestId('pos-card-info').first().click()
    const dialog = page.getByRole('dialog')
    await expect(dialog).toBeVisible()
    await expect(page.getByTestId('prep-steps').locator('li')).toHaveCount(3)
    // All three sections must be on screen in the dark theme too, not just the steps.
    await expect(page.getByTestId('prep-ingredients'), 'المقادير is on the dark card').toBeVisible()
    await expect(page.getByTestId('prep-ingredients').locator('li')).toHaveCount(2)
    await expect(page.getByTestId('prep-serving'), 'التقديم is on the dark card').toBeVisible()
    await expect(page.getByTestId('prep-serving').locator('li')).toHaveCount(3)

    expect(await dialog.evaluate((el) => el.scrollWidth - el.clientWidth), 'the card itself does not scroll sideways').toBeLessThanOrEqual(2)
    expect(await page.getByTestId('product-card-ingredients').evaluate((el) => el.scrollWidth - el.clientWidth), 'the ingredient table does not scroll sideways').toBeLessThanOrEqual(2)

    // Contrast of the preparation text against its own box, computed from the rendered colours (WCAG ratio, 4.5 is the
    // normal-text minimum). A faint grey on white fails here instead of only looking wrong to the owner.
    const ratio = await page.getByTestId('prep-steps').evaluate((el) => {
      const parse = (c: string) => (c.match(/[\d.]+/g) ?? []).map(Number)
      const lum = (rgb: number[]) => {
        const [r, g, b] = rgb.slice(0, 3).map((v) => { const s = v / 255; return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4 })
        return 0.2126 * r + 0.7152 * g + 0.0722 * b
      }
      const style = getComputedStyle(el.querySelector('li') ?? el)
      const fg = lum(parse(style.color))
      let bgEl: HTMLElement | null = el as HTMLElement
      let bg = [255, 255, 255]
      while (bgEl) {
        const c = getComputedStyle(bgEl).backgroundColor
        if (c && !/rgba\(0, 0, 0, 0\)|transparent/.test(c)) { bg = parse(c); break }
        bgEl = bgEl.parentElement
      }
      const bgL = lum(bg)
      const [hi, lo] = fg > bgL ? [fg, bgL] : [bgL, fg]
      return (hi + 0.05) / (lo + 0.05)
    })
    expect(ratio, `the preparation text contrast is ${ratio.toFixed(2)}:1`).toBeGreaterThanOrEqual(4.5)
    await settle(page)
    await page.screenshot({ path: 'test-results/product-card-dialog-dark.png', fullPage: true })
  } finally { await ctx.close() }
})
