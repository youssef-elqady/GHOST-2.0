import { expect, test } from '@playwright/test'
import { API, pw, staffPage, adminPage, settle, settleOpenSessions } from './support/helpers'

// Real API, throwaway DB (CI only). Runs before zzz-refund-close-shift, which closes the shift, so nothing here closes it.
// Covers: staff withdrawals from the drawer (advance, venue purchase), the blind close refusal, and a staff stock receipt
// that is owed on the supplier account and never touches the drawer.
const H = { 'X-GHOST-Request': '1' }

test('@closes-shift staff drawer withdrawals, blind close refusal, stock receipt on credit', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }
  const cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  expect(cur.status(), 'staff needs an open shift (opened by the earlier specs)').toBe(200)
  const shift = await cur.json()
  const expected = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: A })).json()).expectedCash as number
  const key = () => 'zz9-' + crypto.randomUUID()

  // 1. Advance and venue purchase recorded by staff: the admin's expected cash falls by both, staff replies carry no balance.
  const e0 = await expected()
  const adv = await request.post(`${API}/api/shifts/${shift.id}/cash/withdrawals`, { headers: S, data: { amount: 11, category: 1, reason: 'سلفة', idempotencyKey: key() } })
  expect(adv.status(), 'advance').toBeLessThan(300)
  const advBody = await adv.json()
  expect(Object.keys(advBody).sort(), 'staff reply has no drawer figures').toEqual(['amount', 'transactionId', 'type'])
  const pur = await request.post(`${API}/api/shifts/${shift.id}/cash/expenses`, { headers: S, data: { amount: 13, category: 'مشتريات للمكان', reason: 'أكياس نظافة', idempotencyKey: key() } })
  expect(pur.status(), 'venue purchase').toBeLessThan(300)
  expect(Object.keys(await pur.json()).sort()).toEqual(['amount', 'transactionId', 'type'])
  expect(await expected(), 'expected cash is opening minus both entries').toBe(e0 - 24)
  const noReason = await request.post(`${API}/api/shifts/${shift.id}/cash/expenses`, { headers: S, data: { amount: 5, category: 'مشتريات للمكان', reason: '', idempotencyKey: key() } })
  expect(noReason.status(), 'a purchase needs a note').toBeGreaterThanOrEqual(400)
  const list = await (await request.get(`${API}/api/shifts/${shift.id}/cash/withdrawals`, { headers: S })).json()
  expect(JSON.stringify(list), 'staff list has no balance or totals').not.toMatch(/expectedCash|balance|total/i)
  expect((list as unknown[]).length).toBeGreaterThanOrEqual(2)

  // 2. Blind close: a short count with no reason is refused WITHOUT any figure, and the shift stays open.
  // The close refuses for another reason first if earlier specs left a session unbilled, so the sessions are settled
  // here: the rule under test is the blind-count refusal, not the order the suite happens to run in.
  await settleOpenSessions(request, A, S, shift.id)
  const short = await request.post(`${API}/api/business-days/${shift.businessDayId}/shifts/${shift.id}/close`, { headers: S, data: { actualCash: 0, closingReason: '' } })
  expect(short.status()).toBe(400)
  const shortBody = await short.json()
  expect(shortBody.code).toBe('ReasonRequired')
  expect(JSON.stringify(shortBody), 'no number in the refusal').not.toMatch(/\d/)
  expect((await request.get(`${API}/api/shifts/current`, { headers: S })).status(), 'shift still open').toBe(200)

  // 3. Staff receipt: recorded on credit, drawer untouched, owed on the supplier account at once (a receipt is written approved, 3 Dec 2026).
  const before = await expected()
  const stamp = Date.now().toString().slice(-6)
  const supplierName = `مورد الحساب ${stamp}`
  // Read the supplier's balance before the receipt exists, otherwise the difference is measured against itself.
  const bal0 = await (await request.get(`${API}/api/supplier-payments/balances`, { headers: A })).json()
  const owed0 = (bal0.items as { name: string; balance: number }[]).find((r) => r.name === supplierName)?.balance ?? 0
  const pr = await request.post(`${API}/api/products`, { headers: S, data: { name: `منتج توريد على الحساب ${stamp}`, category: 'مشروبات', unit: 'قطعة', salePrice: 9, minStock: 0, trackStock: true } })
  expect(pr.status()).toBe(201)
  const productId = (await pr.json()).id as string
  const rc = await request.post(`${API}/api/stock-receipts`, { headers: S, data: { shiftId: shift.id, supplierName, invoiceReference: `ZZ9-${stamp}`, idempotencyKey: key(), items: [{ productId, quantity: 4, unitCost: 25 }] } })
  expect(rc.status(), 'staff receipt').toBeLessThan(300)
  const receipt = await rc.json()
  expect(receipt.paymentTerms).toBe('OnCredit')
  expect(receipt.supplierName).toBe(supplierName)
  expect(await expected(), 'drawer untouched by a staff receipt').toBe(before)
  expect(receipt.status, 'a receipt is recorded approved').toBe('Approved')
  expect(receipt.totalCost, 'the receipt is worth 4 x 25').toBe(100)
  const bal1 = await (await request.get(`${API}/api/supplier-payments/balances`, { headers: A })).json()
  const owed1 = (bal1.items as { name: string; balance: number }[]).find((r) => r.name === supplierName)?.balance ?? 0
  expect(owed1 - owed0, `a staff receipt on credit is owed on the supplier account; balances=${JSON.stringify(bal1.items)}; receipt=${JSON.stringify({ status: receipt.status, paymentTerms: receipt.paymentTerms, totalCost: receipt.totalCost, supplierName: receipt.supplierName })}`).toBe(100)
  expect(await expected(), 'still untouched by a credit receipt').toBe(before)

  // UI: staff panel shows their own entries; the admin supplier page shows the owed row. Screenshots for review.
  const s = await staffPage(browser)
  await s.page.getByRole('button', { name: /شيفتي/ }).first().click()
  await expect(s.page.getByTestId('drawer-withdrawals')).toBeVisible()
  await expect(s.page.getByText('أكياس نظافة')).toBeVisible()
  await expect(s.page.getByText(/الرصيد المتوقع|النقدية المتوقعة/)).toHaveCount(0)
  await s.page.screenshot({ path: 'test-results/zz9-staff-withdrawals.png', fullPage: true })
  await s.page.getByRole('button', { name: /توريد المخزون/ }).first().click()
  await settle(s.page)
  await s.page.screenshot({ path: 'test-results/zz9-staff-intake-list.png', fullPage: true })
  const a = await adminPage(browser)
  await a.page.goto('/admin/suppliers'); await settle(a.page)
  await expect(a.page.getByText(supplierName).first()).toBeVisible()
  await a.page.screenshot({ path: 'test-results/zz9-admin-supplier-owed.png', fullPage: true })
})
