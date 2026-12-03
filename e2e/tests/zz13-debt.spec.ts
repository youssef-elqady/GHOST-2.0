import { openShiftWithDrawer } from './support/helpers'
import { expect, test } from '@playwright/test'

// Defect 1 (debt): a sale paid in part completes, the drawer holds only the cash received, the rest is a named debt,
// the admin sees it in a ledger and records a later payment, staff cannot see the ledger. Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

test('partial payment becomes a debt; the admin settles it later; staff never see the ledger', async ({ page, request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    const day = await (await request.get(`${API}/api/business-days/current`, { headers: S })).json()
    const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
    await openShiftWithDrawer(request, S, A)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await cur.json()
  const cashOf = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: A })).json()).expectedCash as number

  // A product with stock
  const name = 'دين ' + Date.now()
  const created = await request.post(`${API}/api/products`, { headers: A, data: { name, category: 'مشروبات', unit: 'قطعة', salePrice: 100 } })
  expect(created.status()).toBeLessThan(300)
  const prod = await created.json()
  const rc = await request.post(`${API}/api/stock-receipts`, { headers: S, data: { shiftId: shift.id, supplierName: 'مورد اختبار', idempotencyKey: 'zz13-r-' + Date.now(), items: [{ productId: prod.id, quantity: 10, unitCost: 10 }] } })
  expect(rc.status()).toBeLessThan(300)
  // Receipts are recorded approved as they are written (3 Dec 2026): no separate approval step exists any more.
  expect((await rc.json()).status, 'a receipt is recorded approved').toBe('Approved')

  // No customer name with a partial payment: refused, nothing sold
  const before = await cashOf()
  const refused = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], amountReceived: 40, idempotencyKey: 'zz13-a-' + Date.now() } })
  expect(refused.status()).toBe(400)
  expect(await cashOf()).toBe(before)

  // With a name: sold, the drawer gets 40 only
  const key = 'zz13-b-' + Date.now()
  const body = { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], amountReceived: 40, allowDebt: true, customerName: 'أحمد علي', idempotencyKey: key }
  const sold = await request.post(`${API}/api/sales/checkout`, { headers: S, data: body })
  expect(sold.status()).toBe(201)
  const sale = await sold.json()
  expect(sale.total).toBe(100)
  expect(sale.paidTotal).toBe(40)
  expect(sale.debtAmount).toBe(60)
  expect(await cashOf()).toBe(before + 40)
  // The same tap again changes nothing
  const again = await request.post(`${API}/api/sales/checkout`, { headers: S, data: body })
  expect(again.status()).toBeLessThan(300)
  expect(await cashOf()).toBe(before + 40)

  // Staff cannot see the ledger
  for (const path of ['/api/debts', `/api/debts/${sale.id}`]) expect((await request.get(`${API}${path}`, { headers: S })).status()).toBe(403)
  expect((await request.post(`${API}/api/debts/${sale.id}/payments`, { headers: S, data: { amount: 1, idempotencyKey: 'x' } })).status()).toBe(403)

  // Admin: the ledger lists it; a payment above the remainder is refused; a valid one lands in the drawer once
  const ledger = await (await request.get(`${API}/api/debts?search=${encodeURIComponent('أحمد علي')}`, { headers: A })).json()
  const row = ledger.items.find((d: { saleId: string }) => d.saleId === sale.id)
  expect(row.remaining).toBe(60)
  expect((await request.post(`${API}/api/debts/${sale.id}/payments`, { headers: A, data: { amount: 61, idempotencyKey: 'zz13-p0-' + Date.now() } })).status()).toBe(400)
  const payKey = 'zz13-p1-' + Date.now()
  expect((await request.post(`${API}/api/debts/${sale.id}/payments`, { headers: A, data: { amount: 25, idempotencyKey: payKey } })).status()).toBe(201)
  expect((await request.post(`${API}/api/debts/${sale.id}/payments`, { headers: A, data: { amount: 25, idempotencyKey: payKey } })).status()).toBeLessThan(300)
  expect(await cashOf()).toBe(before + 40 + 25)
  const after = await (await request.get(`${API}/api/debts/${sale.id}`, { headers: A })).json()
  expect(after.debt.remaining).toBe(35)
  expect(after.payments.length).toBe(1)

  // Admin page shows it in Arabic
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
  await page.goto('/admin/debts')
  await expect(page.getByRole('heading', { name: 'الديون' }).first()).toBeVisible()
  // The ledger is the second tab now: people first, invoices under it.
  await page.getByRole('tab', { name: 'بالفواتير' }).click()
  await expect(page.getByTestId('debt-row').filter({ hasText: 'أحمد علي' })).toBeVisible()
  await page.screenshot({ path: 'test-results/zz13-debts.png', fullPage: true })

  // The invoice debt opens as its own full page, not a side panel (owner, 3 Dec 23:46): no drawer, no sideways scroll,
  // and the payment button and the payments list are both on the page.
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.getByTestId('debt-row').filter({ hasText: 'أحمد علي' }).getByRole('link', { name: 'تفاصيل وسداد' }).first().click()
  await page.waitForURL(/\/admin\/debts\//)
  await expect(page.locator('.drawer')).toHaveCount(0)
  await expect(page.getByTestId('debt-detail')).toBeVisible()
  const overflowX = await page.evaluate(() => document.scrollingElement ? document.scrollingElement.scrollWidth - document.scrollingElement.clientWidth : 0)
  expect(overflowX, 'no sideways scroll at 1366x768').toBeLessThanOrEqual(2)
  await expect(page.getByRole('button', { name: 'تسجيل السداد' })).toBeVisible()
  await expect(page.getByText('سدادات هذا الدين')).toBeVisible()
  await page.screenshot({ path: 'test-results/zz13-debt-page.png', fullPage: true })
})
