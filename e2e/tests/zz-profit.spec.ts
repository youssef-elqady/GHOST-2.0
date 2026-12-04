import { expect, test } from '@playwright/test'

// Profit side: a product's cost and margin on the products screen, and a real income statement (revenue − cost of
// goods − expenses = net profit) on the profit page. Numbers are checked against the API, then read off the screen.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'

test('profit: cost and margin per item, income statement and category margins', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const problems: string[] = []
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }

  const shift = await request.get(`${API}/api/shifts/current`, { headers: S })
  expect(shift.status(), 'staff needs an open shift').toBe(200)
  const shiftId = (await shift.json()).id as string

  // One product: bought 10 at 8, sold 2 at 20.
  const created = await request.post(`${API}/api/products`, { headers: A, data: { name: 'عصير مانجو', category: 'مشروبات طاقة', unit: 'علبة', salePrice: 20, minStock: 0, trackStock: true } })
  expect(created.status(), 'create product').toBe(201)
  const productId = (await created.json()).id as string
  const received = await request.post(`${API}/api/stock-receipts`, {
    headers: S,
    data: { shiftId, supplierName: 'مصطفى حسنين', invoiceReference: 'SUP-P1', idempotencyKey: crypto.randomUUID(), items: [{ productId, quantity: 10, unitCost: 8 }] },
  })
  expect(received.status(), 'receive stock').toBe(201)
  const sold = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId, items: [{ productId, quantity: 2 }], idempotencyKey: crypto.randomUUID() } })
  expect(sold.status(), 'sell two').toBe(201)
  expect((await sold.json()).total).toBe(40)

  const today = new Date()
  const from = new Date(today.getFullYear(), today.getMonth(), today.getDate() - 1).toISOString()
  const to = new Date(today.getFullYear(), today.getMonth(), today.getDate() + 1).toISOString()
  const profit = await (await request.get(`${API}/api/reports/profit?from=${from}&to=${to}`, { headers: A })).json()
  const s = profit.statement
  // The statement must add up on its own, whatever the shop recorded today.
  // What staff took at the staff price is its own revenue line, so it is part of net revenue.
  expect(s.netRevenue).toBe(s.grossRevenue + (s.staffRevenue ?? 0) - s.refunds)
  expect(s.grossProfit).toBe(s.netRevenue - s.productCost)
  expect(s.netProfit).toBe(s.grossProfit - s.operatingExpenses)
  expect(s.grossRevenue).toBeGreaterThanOrEqual(40)

  const margins = await (await request.get(`${API}/api/reports/margins?from=${from}&to=${to}`, { headers: A })).json() as { name: string; units: number; revenue: number; cost: number; profit: number; marginPercent: number }[]
  const mine = margins.find((r) => r.name === 'عصير مانجو')
  expect(mine, 'the sold product appears in the margin report').toBeTruthy()
  expect(mine!.units).toBe(2)
  expect(mine!.revenue).toBe(40)
  expect(mine!.cost).toBe(16)
  expect(mine!.profit).toBe(24)
  expect(mine!.marginPercent).toBe(60)

  const ac = await browser.newContext(); const ap = await ac.newPage()
  ap.on('pageerror', (e) => problems.push('pageerror ' + e.message))
  ap.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  await ap.goto('/admin/login')
  await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click(); await ap.waitForURL(/\/admin$/)

  // 1) Products screen: selling price, cost, profit per piece, margin.
  const t0 = Date.now()
  await ap.goto('/admin/products')
  const productCard = ap.locator('article', { hasText: 'عصير مانجو' }).first()
  await expect(productCard).toBeVisible({ timeout: 20_000 })
  await productCard.getByRole('button', { name: 'تفاصيل' }).click()
  const productRow = ap.getByRole('dialog')
  await productRow.getByText('عرض المزيد').click()
  console.log(`PERF products page ready in ${Date.now() - t0} ms`)
  await expect(productRow).toContainText('20 ج.م')
  await expect(productRow).toContainText('8 ج.م')
  await expect(productRow).toContainText('12 ج.م')
  await expect(productRow).toContainText('60%')
  await ap.screenshot({ path: 'test-results/profit-1-products-cost-margin.png', fullPage: true })

  // 2) Profit page: the same net profit the API computed, and the product's margin row.
  const t1 = Date.now()
  await ap.goto('/admin/profit')
  const net = ap.getByTestId('profit-net')
  await expect(net).toBeVisible({ timeout: 25_000 })
  const readyMs = Date.now() - t1
  console.log(`PERF profit page ready in ${readyMs} ms`)
  expect(readyMs, 'profit page should not hang').toBeLessThan(15_000)
  const expectedNet = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(s.netProfit)
  await expect(net).toHaveText(`${expectedNet} ج.م`)
  const marginRow = ap.getByTestId('product-margins').getByRole('row', { name: /عصير مانجو/ })
  await expect(marginRow).toContainText('40 ج.م')
  await expect(marginRow).toContainText('16 ج.م')
  await expect(marginRow).toContainText('24 ج.م')
  // The percentage prints one decimal and carries a leading LRM (one shape for every percentage, 4cb7cf9), so the
  // row reads "60.0%" and not "60%". The figure is the same; only the shape of it is fixed.
  await expect(marginRow).toContainText('60.0%')
  await expect(ap.getByTestId('category-margins').getByRole('row', { name: /مشروبات طاقة/ })).toContainText('24 ج.م')
  await ap.screenshot({ path: 'test-results/profit-2-income-statement.png', fullPage: true })

  expect(problems).toEqual([])
})
