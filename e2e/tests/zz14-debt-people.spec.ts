import { amountRe, openShiftWithDrawer } from './support/helpers'
import { expect, test } from '@playwright/test'

// Debts as people (owner, 3 Dec 23:36): رضا had 25 from a shift and 100 the admin wrote by hand, and he wants ONE person
// with 125 and the breakdown under it. Paying the person clears the oldest source first, every source stays traceable, and
// the detail opens as a full page, never a side panel (23:46). Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }
const person = 'سامي فتحي'
const other = 'نادية سمير'

test('two sources on one person are one total; paying the person clears the oldest source first, once', async ({ page, request }) => {
  test.setTimeout(180_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    await openShiftWithDrawer(request, S, A)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await cur.json()
  const cashOf = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: A })).json()).expectedCash as number

  // Source 1: an invoice with a partial payment (60 owed).
  const name = 'دين شخص ' + Date.now()
  const created = await request.post(`${API}/api/products`, { headers: A, data: { name, category: 'مشروبات', unit: 'قطعة', salePrice: 100 } })
  expect(created.status()).toBeLessThan(300)
  const prod = await created.json()
  const rc = await request.post(`${API}/api/stock-receipts`, { headers: S, data: { shiftId: shift.id, supplierName: 'مورد اختبار', idempotencyKey: 'zz14-r-' + Date.now(), items: [{ productId: prod.id, quantity: 10, unitCost: 10 }] } })
  expect(rc.status()).toBeLessThan(300)
  const before = await cashOf()
  const sold = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], amountReceived: 40, allowDebt: true, customerName: person, idempotencyKey: 'zz14-b-' + Date.now() },
  })
  expect(sold.status()).toBe(201)
  expect((await sold.json()).debtAmount).toBe(60)

  // Source 2: a debt the admin writes by hand on the same person (40 owed).
  const manual = await request.post(`${API}/api/manual-debts`, {
    headers: A,
    data: { debtorName: person, amount: 40, reason: 'دين يدوي', idempotencyKey: 'zz14-m-' + Date.now() },
  })
  expect(manual.status()).toBe(201)

  // One person, one total, two sources.
  const people = await (await request.get(`${API}/api/debts/people?search=${encodeURIComponent(person)}`, { headers: A })).json()
  const one = people.filter((p: { name: string }) => p.name === person)
  expect(one.length, 'the same person is one row, not two').toBe(1)
  expect(one[0].total).toBe(100)
  expect(one[0].remaining).toBe(100)
  expect(one[0].sources.length).toBe(2)
  const invoiceSource = one[0].sources.find((s: { kind: string }) => s.kind === 'Invoice')
  const manualSource = one[0].sources.find((s: { kind: string }) => s.kind === 'Manual')
  expect(invoiceSource.remaining).toBe(60)
  expect(manualSource.remaining).toBe(40)

  // Paying the person: the amount clears the oldest source first, and the drawer takes exactly what was collected.
  const payKey = 'zz14-p-' + Date.now()
  const paid = await request.post(`${API}/api/debts/people/payments`, { headers: A, data: { key: one[0].key, amount: 70, note: 'سداد', idempotencyKey: payKey } })
  expect(paid.status()).toBe(201)
  const paidBody = await paid.json()
  expect(paidBody.remaining).toBe(30)
  const afterInvoice = paidBody.sources.find((s: { kind: string }) => s.kind === 'Invoice')
  const afterManual = paidBody.sources.find((s: { kind: string }) => s.kind === 'Manual')
  expect(afterInvoice.paid).toBe(60)
  expect(afterInvoice.remaining).toBe(0)
  expect(afterManual.paid).toBe(10)
  expect(afterManual.remaining).toBe(30)
  expect(await cashOf()).toBe(before + 40 + 70)

  // The same tap again takes nothing more.
  const again = await request.post(`${API}/api/debts/people/payments`, { headers: A, data: { key: one[0].key, amount: 70, note: 'سداد', idempotencyKey: payKey } })
  expect(again.status()).toBe(201)
  expect((await again.json()).replay).toBe(true)
  expect(await cashOf()).toBe(before + 40 + 70)

  // More than the person owes is refused and nothing moves.
  const tooMuch = await request.post(`${API}/api/debts/people/payments`, { headers: A, data: { key: one[0].key, amount: 31, idempotencyKey: 'zz14-x-' + Date.now() } })
  expect(tooMuch.status()).toBe(400)
  expect(await cashOf()).toBe(before + 40 + 70)

  // Staff cannot see or use any of it.
  expect((await request.get(`${API}/api/debts/people`, { headers: S })).status()).toBe(403)
  expect((await request.post(`${API}/api/debts/people/payments`, { headers: S, data: { key: one[0].key, amount: 1, idempotencyKey: 'zz14-s' } })).status()).toBe(403)

  // A second person with two untouched sources, for the screen: one row, one total, two sources under it.
  const sold2 = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], amountReceived: 40, allowDebt: true, customerName: other, idempotencyKey: 'zz14-b2-' + Date.now() },
  })
  expect(sold2.status()).toBe(201)
  expect((await request.post(`${API}/api/manual-debts`, { headers: A, data: { debtorName: other, amount: 40, reason: 'دين يدوي', idempotencyKey: 'zz14-m2-' + Date.now() } })).status()).toBe(201)

  // The screen: one row per person, and the detail is a full page, not a drawer.
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/admin/debts')
  await expect(page.getByRole('heading', { name: 'الديون' }).first()).toBeVisible()
  await expect(page.getByRole('tab', { name: 'بالأشخاص' })).toHaveAttribute('aria-selected', 'true')
  const row = page.getByTestId('person-debt-row').filter({ hasText: other })
  await expect(row).toHaveCount(1)
  // Anchored: the remaining cell holds exactly 100, not any text that happens to contain "100".
  await expect(row.getByTestId('person-row-remaining')).toHaveText(amountRe(100))
  await expect(row.getByTestId('person-row-total')).toHaveText(amountRe(100))
  // The person already paid is one row too, showing only what is still open.
  await expect(page.getByTestId('person-debt-row').filter({ hasText: person })).toHaveCount(1)
  await page.screenshot({ path: 'test-results/zz14-debt-people.png', fullPage: true })

  await row.getByRole('link', { name: 'تفاصيل وسداد' }).click()
  await page.waitForURL(/\/admin\/debts\//)
  await expect(page.locator('.drawer')).toHaveCount(0)
  await expect(page.getByTestId('person-total')).toHaveText(amountRe(100))
  await expect(page.getByTestId('person-paid')).toHaveText(amountRe(0))
  await expect(page.getByTestId('person-remaining')).toHaveText(amountRe(100))
  await expect(page.getByTestId('person-source-row')).toHaveCount(2)
  // Sideways scrolling is what he refuses; ordinary vertical scroll is fine.
  const overflowX = await page.evaluate(() => document.scrollingElement ? document.scrollingElement.scrollWidth - document.scrollingElement.clientWidth : 0)
  expect(overflowX, 'no sideways scroll at 1366x768').toBeLessThanOrEqual(2)
  await expect(page.getByRole('button', { name: 'تسجيل السداد' })).toBeVisible()
  await page.screenshot({ path: 'test-results/zz14-debt-person-page.png', fullPage: true })
})
