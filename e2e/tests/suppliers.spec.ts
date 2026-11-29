import { expect, test, type Page } from '@playwright/test'

// Suppliers over real receipts: staff pick a saved supplier name, the admin sees one page per supplier with what was
// taken, at what price and when, and can select rows and total their money. Real API + SQL Server, CI only.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'

test('suppliers: grouped from receipts, per-supplier report, selection total', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const problems: string[] = []
  const watch = (p: Page) => {
    p.on('pageerror', (e) => problems.push('pageerror ' + e.message))
    p.on('response', (r) => {
      if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(new URL(r.url()).pathname)))
        problems.push(`${r.status()} ${new URL(r.url()).pathname}`)
    })
  }

  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }

  const shift = await request.get(`${API}/api/shifts/current`, { headers: S })
  expect(shift.status(), 'staff needs an open shift (opened by an earlier spec)').toBe(200)
  const shiftId = (await shift.json()).id as string

  // Two products and two deliveries from the same supplier, typed slightly differently by staff.
  const mk = async (name: string, salePrice: number) => {
    const r = await request.post(`${API}/api/products`, { headers: S, data: { name, category: 'مشروبات', unit: 'قطعة', salePrice, minStock: 0, trackStock: true } })
    expect(r.status(), `create product ${name}`).toBe(201)
    return (await r.json()).id as string
  }
  const water = await mk('مياه معدنية ٦٠٠', 5)
  const chips = await mk('شيبسي كبير', 10)

  const receipt = async (supplierName: string, invoice: string, productId: string, quantity: number, unitCost: number) => {
    const r = await request.post(`${API}/api/stock-receipts`, {
      headers: S,
      data: { shiftId, supplierName, invoiceReference: invoice, idempotencyKey: crypto.randomUUID(), items: [{ productId, quantity, unitCost }] },
    })
    expect(r.status(), `create receipt ${invoice}`).toBe(201)
    return (await r.json()).totalCost as number
  }
  const first = await receipt('مصطفى حسنين', 'SUP-1', water, 10, 7) // 70
  const second = await receipt('  مصطفى   حسنين ', 'SUP-2', chips, 5, 9) // 45
  expect(first + second).toBe(115)

  // 1) Staff intake: the supplier typed before is offered in the picker.
  const sc = await browser.newContext(); const sp = await sc.newPage(); watch(sp)
  await sp.goto('/')
  await sp.getByPlaceholder('اسم المستخدم').fill('e2e_staff'); await sp.getByPlaceholder('كلمة المرور').fill(pw)
  await sp.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await sp.getByRole('button', { name: /توريد المخزون/ }).first().click()
  await expect(sp.locator('#intake-supplier-names option[value="مصطفى حسنين"]')).toHaveCount(1, { timeout: 15_000 })
  await expect(sp.getByLabel('المورد')).toHaveAttribute('list', 'intake-supplier-names')
  await sp.screenshot({ path: 'test-results/sup-1-staff-picker.png', fullPage: true })

  // 2) Admin list: one supplier, two receipts, the money added up, measured load time.
  const ac = await browser.newContext(); const ap = await ac.newPage(); watch(ap)
  await ap.goto('/admin/login')
  await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click(); await ap.waitForURL(/\/admin$/)
  // The sidebar groups pages; the supplier link lives under "المنتجات والمخزون".
  await ap.getByRole('button', { name: /المنتجات والمخزون/ }).click()
  const navLink = ap.getByRole('link', { name: /الموردون/ }).first()
  await expect(navLink).toBeVisible()
  const t0 = Date.now()
  await navLink.click()
  await ap.waitForURL(/\/admin\/suppliers$/)
  const row = ap.getByTestId('supplier-row').filter({ hasText: 'مصطفى حسنين' })
  await expect(row).toBeVisible({ timeout: 20_000 })
  const listMs = Date.now() - t0
  await expect(row).toContainText('115 ج.م')
  await expect(row).toContainText('2')
  console.log(`PERF suppliers list page ready in ${listMs} ms`)
  expect(listMs, 'supplier list should not hang').toBeLessThan(10_000)
  await ap.screenshot({ path: 'test-results/sup-2-admin-list.png', fullPage: true })

  // 3) Select the supplier and total the selected money.
  await row.getByRole('checkbox').check()
  await expect(ap.getByTestId('supplier-selection-cost')).toHaveText('115 ج.م')
  await ap.screenshot({ path: 'test-results/sup-3-selection-total.png', fullPage: true })

  // 4) The supplier page: what was taken, quantities, prices, dates.
  const t1 = Date.now()
  await row.getByRole('link', { name: 'مصطفى حسنين' }).click()
  await ap.waitForURL(/\/admin\/suppliers\/s-/)
  await expect(ap.getByTestId('supplier-product-row')).toHaveCount(2, { timeout: 20_000 })
  const detailMs = Date.now() - t1
  console.log(`PERF supplier page ready in ${detailMs} ms`)
  expect(detailMs, 'supplier page should not hang').toBeLessThan(10_000)
  const waterRow = ap.getByTestId('supplier-product-row').filter({ hasText: 'مياه معدنية ٦٠٠' })
  await expect(waterRow).toContainText('10')
  await expect(waterRow).toContainText('7 ج.م')
  await expect(waterRow).toContainText('70 ج.م')
  const chipsRow = ap.getByTestId('supplier-product-row').filter({ hasText: 'شيبسي كبير' })
  await expect(chipsRow).toContainText('9 ج.م')
  await expect(ap.getByTestId('supplier-receipt-row')).toHaveCount(2)
  await expect(ap.getByTestId('supplier-receipt-row').filter({ hasText: 'SUP-1' })).toContainText('70 ج.م')
  await ap.screenshot({ path: 'test-results/sup-4-supplier-page.png', fullPage: true })

  // 5) Select both deliveries and total them.
  await ap.getByLabel('تحديد كل التوريدات في الصفحة').check()
  await expect(ap.getByTestId('receipt-selection-cost')).toHaveText('115 ج.م')
  await expect(ap.getByTestId('receipt-selection-total')).toContainText('15')
  await ap.screenshot({ path: 'test-results/sup-5-receipt-total.png', fullPage: true })

  expect(problems).toEqual([])
})
