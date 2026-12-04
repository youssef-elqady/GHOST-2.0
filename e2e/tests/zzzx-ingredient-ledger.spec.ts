import { expect, test } from '@playwright/test'
import { API, adminPage, openShiftWithDrawer, pw, settle } from './support/helpers'

// The owner's gap (4 Dec): a raw material had no screen for its own movements. This builds a small history on one
// ingredient (a delivery of 4 cartons, a sale that takes a quarter litre, a wasted 100 ml), opens the ledger page by
// the link on the ingredients page, and checks every column, the running balance, the date filter, and that the page
// fits 1366x768 and 1280x720 with no sideways scroll. Screenshots are the proof a person can read.
test('the ingredient ledger: deliveries, sale deductions, adjustments and the running balance, on one page', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}`, 'X-GHOST-Request': '1' }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  await openShiftWithDrawer(request, S, A)
  const shiftId = (await (await request.get(`${API}/api/shifts/current`, { headers: S })).json()).id as string

  const stamp = Date.now().toString().slice(-6)
  const ingredientName = `لبن دفتر ${stamp}`
  const drinkName = `مشروب دفتر ${stamp}`
  const invoice = `INV-L${stamp}`

  const ing = await (await request.post(`${API}/api/ingredients`, { headers: A, data: { name: ingredientName, unitKind: 'Volume' } })).json()
  expect(ing.id, 'the ingredient was created').toBeTruthy()
  expect((await request.put(`${API}/api/ingredients/${ing.id}/unit`, { headers: A, data: { kind: 'Volume', packName: 'كرتونة', packSize: 1000 } })).status(), 'pack defined').toBeLessThan(300)
  const drink = await (await request.post(`${API}/api/products`, { headers: A, data: { name: drinkName, category: 'مشروبات', unit: 'كوب', salePrice: 40, trackStock: false } })).json()
  expect((await request.put(`${API}/api/products/${drink.id}/recipe/${ing.id}`, { headers: A, data: { quantity: 250 } })).status(), 'recipe line').toBeLessThan(300)

  const receipt = await request.post(`${API}/api/stock-receipts`, {
    headers: S,
    data: { shiftId, supplierName: `مورد دفتر ${stamp}`, invoiceReference: invoice, idempotencyKey: `ledger-${stamp}`, items: [{ productId: ing.id, quantity: 4000, unitCost: 0.03 }] },
  })
  expect(receipt.status(), 'the delivery was recorded').toBeLessThan(300)
  const sale = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId, items: [{ productId: drink.id, quantity: 1 }], idempotencyKey: `ledger-sale-${stamp}` } })
  expect(sale.status(), 'the drink was sold').toBeLessThan(300)
  const invoiceNumber = (await sale.json()).invoiceNumber as string
  const waste = await request.post(`${API}/api/products/${ing.id}/movements`, { headers: A, data: { type: 'Waste', quantity: 100, reason: `انسكب ${stamp}` } })
  expect(waste.status(), 'the waste was recorded').toBeLessThan(300)

  // The API ledger: newest first, stored balance after each row.
  const api = await (await request.get(`${API}/api/ingredients/${ing.id}/ledger`, { headers: A })).json()
  expect(api.rows.map((r: { balanceAfter: number }) => r.balanceAfter), 'running balance, newest first').toEqual([3650, 3750, 4000])
  expect(api.rows.map((r: { kind: string }) => r.kind)).toEqual(['Adjustment', 'SaleDeduction', 'Delivery'])
  expect((await request.get(`${API}/api/ingredients/${ing.id}/ledger`, { headers: S })).status(), 'staff cannot read the ledger').toBe(403)
  const before = (await (await request.get(`${API}/api/products/${ing.id}/movements?take=50`, { headers: A })).json()).length

  const { ctx, page } = await adminPage(browser)
  try {
    for (const size of [{ width: 1366, height: 768 }, { width: 1280, height: 720 }]) {
      await page.setViewportSize(size)
      await page.goto('/admin/ingredients')
      await settle(page)
      await page.getByTestId('ingredients-table').locator('tbody tr', { hasText: ingredientName }).getByTestId('ingredient-ledger-link').click()
      await page.waitForURL(new RegExp(`/admin/ingredients/${ing.id}$`))
      await settle(page)

      const table = page.getByTestId('ingredient-ledger')
      await expect(page.getByRole('heading', { name: /حركة/ }).first(), 'the page has its own title').toBeVisible()
      const rows = table.locator('tbody tr')
      await expect(rows, 'three movements, no more').toHaveCount(3)
      // Newest first: waste, sale, delivery.
      await expect(rows.nth(0)).toContainText('تسوية')
      await expect(rows.nth(0)).toContainText(`انسكب ${stamp}`)
      await expect(rows.nth(0)).toContainText('3650')
      await expect(rows.nth(1)).toContainText('خصم من بيع')
      await expect(rows.nth(1)).toContainText(invoiceNumber)
      await expect(rows.nth(1)).toContainText('-250')
      await expect(rows.nth(1)).toContainText('3750')
      await expect(rows.nth(2)).toContainText('توريد')
      await expect(rows.nth(2)).toContainText(invoice)
      await expect(rows.nth(2)).toContainText('+4000')
      await expect(rows.nth(2)).toContainText('+4 كرتونة')
      await expect(rows.nth(2)).toContainText('E2E Staff')
      await expect(rows.nth(2).locator('td').last()).toContainText('4000')

      const scrollers = await page.evaluate(() => {
        const out: string[] = []
        const root = document.documentElement
        if (root.scrollWidth - root.clientWidth > 2) out.push(`page ${root.scrollWidth} > ${root.clientWidth}`)
        for (const el of Array.from(document.querySelectorAll<HTMLElement>('body *'))) {
          if (!/auto|scroll/.test(getComputedStyle(el).overflowX) || el.clientWidth === 0) continue
          if (el.scrollWidth - el.clientWidth > 2) out.push(`${el.tagName}.${el.className} ${el.scrollWidth} > ${el.clientWidth}`)
        }
        return out
      })
      expect(scrollers, `the ledger scrolls sideways at ${size.width}x${size.height}`).toEqual([])
      await page.screenshot({ path: `test-results/ingredient-ledger-${size.width}x${size.height}.png`, fullPage: false })
    }

    // Date filter: a range that ends yesterday shows nothing, and the page still reports the balance it opens at.
    await page.setViewportSize({ width: 1366, height: 768 })
    const yesterday = new Date(Date.now() - 86_400_000).toISOString().slice(0, 10)
    await page.getByLabel('إلى تاريخ').fill(yesterday)
    await settle(page)
    await expect(page.getByTestId('ledger-range-text'), 'the range is also written in Arabic words').toContainText('إلى')
    await expect(page.getByText('لا توجد حركات'), 'nothing before today').toBeVisible()
    await page.screenshot({ path: 'test-results/ingredient-ledger-filter-empty.png' })
    await page.getByRole('button', { name: 'كل الفترة' }).click()
    await settle(page)
    await expect(page.getByTestId('ingredient-ledger').locator('tbody tr')).toHaveCount(3)
  } finally {
    await ctx.close()
  }

  const after = (await (await request.get(`${API}/api/products/${ing.id}/movements?take=50`, { headers: A })).json()).length
  expect(after, 'looking at the ledger wrote nothing').toBe(before)
})
