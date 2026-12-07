import { expect, test } from '@playwright/test'
import { openAdmin, tokens } from './support/qa'
import { API, amountRe, openShiftWithDrawer, pageReady } from '../tests/support/helpers'

/**
 * The screen against the database. Everything a screen shows comes from the API, so the API is the read-back: a value
 * the product created is read from the endpoint that serves the screen, then found on the screen itself and compared.
 * A number that agrees with itself in two places is a number the owner can trust when he is not standing there.
 *
 * These checks create their own rows through the API with a stamp in the name, so they cannot collide with the seed and
 * cannot pass by finding a row some earlier spec happened to leave behind.
 */

test('a product created through the API appears on the products screen with its own name and price, and the detail agrees', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const { admin } = await tokens(request)
  const stamp = Date.now().toString().slice(-6)
  const name = `منتج-تدقيق-${stamp}`
  const price = 123 // whole EGP: every invoice total is a whole number of pounds (BD-13)
  const created = await request.post(`${API}/api/products`, {
    headers: admin,
    data: { name, category: 'مشروبات', unit: 'قطعة', salePrice: price, minStock: 0, trackStock: false },
  })
  expect(created.status(), `create the product: ${await created.text()}`).toBeLessThan(300)
  const product = (await created.json()) as { id: string; salePrice: number; name: string }
  expect(product.salePrice, 'the API stored the price it was given').toBeCloseTo(price, 2)

  // Read it back from the endpoint that feeds the screen, not from the response to the write.
  const list = (await (await request.get(`${API}/api/products?search=${encodeURIComponent(name)}`, { headers: admin })).json()) as { id: string; salePrice: number }[]
  const stored = list.find((p) => p.id === product.id)
  expect(stored, 'the product is in the list the screen reads').toBeTruthy()
  expect(stored?.salePrice, 'the stored price is the one the owner will see').toBeCloseTo(price, 2)

  const { ctx, page } = await openAdmin(browser)
  try {
    await page.setViewportSize({ width: 1366, height: 768 })
    await page.goto('/admin/products')
    await pageReady(page)
    await page.getByLabel('بحث عن منتج').first().fill(String(stamp))
    const row = page.locator('article.calm-device-row').filter({ hasText: name }).first()
    await expect(row, 'the product row is on the screen').toBeVisible({ timeout: 20_000 })
    await expect(row.locator('.calm-device-rate'), 'the row shows the price the API stored').toHaveText(amountRe(price))
    await row.getByRole('button', { name: 'تفاصيل' }).click()
    await expect(page.getByTestId('product-price'), 'the detail shows the same price as the row').toHaveText(amountRe(price))
    await page.screenshot({ path: 'qa-artifacts/parity/product-price.png', fullPage: true })
  } finally {
    await ctx.close()
  }
})

test('a sale made through the API is one invoice on the sales screen with the same total', async ({ browser, request }) => {
  test.setTimeout(300_000)
  const { admin, staff } = await tokens(request)
  const stamp = Date.now().toString().slice(-6)
  const name = `فاتورة-تدقيق-${stamp}`
  const price = 78 // whole EGP (BD-13)

  const made = await request.post(`${API}/api/products`, {
    headers: admin,
    data: { name, category: 'مشروبات', unit: 'قطعة', salePrice: price, minStock: 0, trackStock: false },
  })
  expect(made.status(), `create the product: ${await made.text()}`).toBeLessThan(300)
  const product = (await made.json()) as { id: string }

  // A sale needs an open shift, and a shift needs the venue day.
  await request.post(`${API}/api/business-days`, { headers: admin, data: { businessDate: new Date().toISOString().slice(0, 10) } })
  await openShiftWithDrawer(request, staff, admin)
  const shift = await request.get(`${API}/api/shifts/current`, { headers: staff })
  expect(shift.status(), 'a shift is open for the sale').toBe(200)
  const shiftId = ((await shift.json()) as { id: string }).id

  const sold = await request.post(`${API}/api/sales/checkout`, {
    headers: staff,
    data: { shiftId, items: [{ productId: product.id, quantity: 1 }], idempotencyKey: `qa-parity-${stamp}` },
  })
  expect(sold.status(), `sell one unit: ${await sold.text()}`).toBeLessThan(300)
  const sale = (await sold.json()) as { id: string; invoiceNumber: string; total: number }
  expect(sale.total, 'the server charged the product price with no discount').toBeCloseTo(price, 2)

  const { ctx, page } = await openAdmin(browser)
  try {
    await page.setViewportSize({ width: 1366, height: 768 })
    await page.goto('/admin/sales')
    await pageReady(page)
    await page.getByLabel('بحث برقم الفاتورة').first().fill(sale.invoiceNumber)
    await page.getByRole('button', { name: 'بحث', exact: true }).first().click()
    const row = page.locator('article.calm-device-row').filter({ hasText: sale.invoiceNumber }).first()
    await expect(row, 'the invoice the API created is on the sales screen').toBeVisible({ timeout: 20_000 })
    await expect(row, 'the row shows the total the server charged').toContainText(amountRe(sale.total))
    await page.screenshot({ path: 'qa-artifacts/parity/sale-total.png', fullPage: true })
  } finally {
    await ctx.close()
  }
})
