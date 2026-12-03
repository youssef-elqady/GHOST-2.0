import { expect, test } from '@playwright/test'
import { API, pw } from './support/helpers'

// Real API, throwaway DB (CI only). Reversals must put things back exactly once:
//  - a reversed staff consumption returns the stock (S1),
//  - a reversed drawer supplier payment returns the cash to the shift, and a second reversal is refused (E1).
const H = { 'X-GHOST-Request': '1' }

test('reversing a staff consumption restores stock and reversing a drawer payment restores cash, once', async ({ request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }

  const shiftRes = await request.get(`${API}/api/shifts/current`, { headers: S })
  expect(shiftRes.status(), 'staff needs an open shift (opened by an earlier spec)').toBe(200)
  const shiftId = (await shiftRes.json()).id as string
  const cashOf = async () => (await (await request.get(`${API}/api/shifts/${shiftId}/cash`, { headers: A })).json()).expectedCash as number

  const users = await (await request.get(`${API}/api/users?role=Staff&pageSize=100`, { headers: A })).json()
  const staff = (users.items as { id: string; userName: string }[]).find((u) => u.userName === 'e2e_staff')!

  const name = 'عكس-' + Date.now()
  const supplier = 'مورد ' + name
  const created = await request.post(`${API}/api/products`, { headers: A, data: { name, category: 'مشروبات', unit: 'قطعة', salePrice: 20, minStock: 0, trackStock: true } })
  expect(created.status()).toBe(201)
  const productId = (await created.json()).id as string
  const stockOf = async () => {
    const list = await (await request.get(`${API}/api/products?search=${encodeURIComponent(name)}`, { headers: A })).json()
    return ((list.items ?? list) as { id: string; stockQuantity: number }[]).find((p) => p.id === productId)!.stockQuantity
  }

  // 10 units on credit from a new supplier, recorded by staff (the receipt is written approved)
  const rc = await request.post(`${API}/api/stock-receipts`, {
    headers: S, data: { shiftId, supplierName: supplier, invoiceReference: 'R-' + Date.now(), idempotencyKey: crypto.randomUUID(), onCredit: true, items: [{ productId, quantity: 10, unitCost: 5 }] },
  })
  expect(rc.status(), 'receipt').toBe(201)
  const receiptId = (await rc.json()).id as string
  // Receipts are recorded, not queued (3 Dec 2026): the receipt is written approved, so there is nothing to approve after.
  expect((await rc.json()).status, 'a receipt is recorded approved').toBe('Approved')
  expect(await stockOf()).toBe(10)

  // staff consumption: 3 taken, then reversed (S1)
  const take = await request.post(`${API}/api/staff-consumptions`, { headers: A, data: { productId, quantity: 3, staffUserId: staff.id } })
  expect(take.status(), 'consumption').toBe(201)
  const consumptionId = (await take.json()).id as string
  expect(await stockOf(), 'stock after taking 3').toBe(7)
  expect((await request.post(`${API}/api/staff-consumptions/${consumptionId}/reverse`, { headers: A, data: { reason: 'اختبار' } })).status(), 'reverse consumption').toBeLessThan(300)
  expect(await stockOf(), 'stock after reversal must be back to 10').toBe(10)
  expect((await request.post(`${API}/api/staff-consumptions/${consumptionId}/reverse`, { headers: A, data: {} })).status(), 'second reversal refused').toBe(400)
  expect(await stockOf(), 'a refused reversal changes nothing').toBe(10)

  // supplier payment from the drawer: cash goes out once, comes back once (E1)
  const before = await cashOf()
  const pay = await request.post(`${API}/api/supplier-payments`, { headers: A, data: { supplierName: supplier, amount: 20, source: 'Drawer', idempotencyKey: crypto.randomUUID() } })
  expect(pay.status(), 'payment').toBeLessThan(300)
  const paymentId = (await pay.json()).paymentId as string
  expect(await cashOf(), 'drawer after paying 20').toBe(before - 20)

  const [r1, r2] = await Promise.all([
    request.post(`${API}/api/supplier-payments/${paymentId}/reverse`, { headers: A, data: { reason: 'اختبار' } }),
    request.post(`${API}/api/supplier-payments/${paymentId}/reverse`, { headers: A, data: { reason: 'اختبار' } }),
  ])
  const ok = [r1, r2].filter((r) => r.status() < 300).length
  expect(ok, 'exactly one of two parallel reversals succeeds').toBe(1)
  expect(await cashOf(), 'drawer back to where it was, not above').toBe(before)
})
