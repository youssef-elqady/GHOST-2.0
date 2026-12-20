import { openShiftWithDrawer } from './support/helpers'
import { expect, test } from '@playwright/test'

// NEW spec (v2). UNRUN: written without a compiler or a database. Real API, throwaway DB (CI only).
// Staff debts (name + remaining only), customers list, special price priced on the server, worker withdrawal out of the drawer, admin-only balances.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

test('v2: customers, staff debts, special price, worker withdrawal', async ({ request }) => {
  test.setTimeout(150_000)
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

  // Customers: same name with other spelling returns the same person
  const unique = Date.now()
  const c1 = await (await request.post(`${API}/api/customers`, { headers: S, data: { name: `أحمد ${unique}` } })).json()
  const c2 = await (await request.post(`${API}/api/customers`, { headers: S, data: { name: `احمد  ${unique}` } })).json()
  expect(c2.id).toBe(c1.id)

  // Product with a special price (admin only)
  const prod = await (await request.post(`${API}/api/products`, { headers: A, data: { name: 'خاص ' + unique, category: 'مشروبات', unit: 'قطعة', salePrice: 100 } })).json()
  const rc = await request.post(`${API}/api/stock-receipts`, { headers: S, data: { shiftId: shift.id, supplierName: 'مورد', idempotencyKey: 'zz14-r-' + unique, items: [{ productId: prod.id, quantity: 10, unitCost: 10 }] } })
  // Receipts are recorded approved as they are written (3 Dec 2026): no separate approval step exists any more.
  expect((await rc.json()).status, 'a receipt is recorded approved').toBe('Approved')
  expect((await request.get(`${API}/api/special-prices`, { headers: S })).status()).toBe(403)
  expect((await request.put(`${API}/api/special-prices/products/${prod.id}`, { headers: S, data: { specialPrice: 70 } })).status()).toBe(403)
  expect((await request.put(`${API}/api/special-prices/products/${prod.id}`, { headers: A, data: { specialPrice: 150 } })).status()).toBe(400) // above normal
  expect((await request.put(`${API}/api/special-prices/products/${prod.id}`, { headers: A, data: { specialPrice: 70 } })).status()).toBe(200)

  // Special sale without a beneficiary is refused; with one the server prices it at 70
  const noWho = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], specialPrice: true, idempotencyKey: 'zz14-a-' + unique } })
  expect(noWho.status()).toBe(400)
  const sold = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], specialPrice: true, customerId: c1.id, idempotencyKey: 'zz14-b-' + unique } })
  expect(sold.status()).toBe(201)
  const sale = await sold.json()
  expect(sale.total).toBe(70)
  expect(sale.isSpecialPrice).toBe(true)
  const uses = await (await request.get(`${API}/api/special-prices/uses`, { headers: A })).json()
  expect(uses.items.some((u: { saleId: string; difference: number }) => u.saleId === sale.id && u.difference === 30)).toBe(true)

  // Partial payment against the customer: staff see name + remaining only
  const debtSale = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], amountReceived: 40, allowDebt: true, customerId: c1.id, idempotencyKey: 'zz14-c-' + unique } })
  expect(debtSale.status()).toBe(201)
  // The server answers for the name it is given: there is no register for a cashier to read.
  const ask = encodeURIComponent(`أحمد ${unique}`)
  const list = await (await request.get(`${API}/api/staff/debts?search=${ask}`, { headers: S })).json()
  const mine = list.items.find((d: { customerId: string }) => d.customerId === c1.id)
  expect(mine.remaining).toBe(60) // 100 invoice - 40 received
  expect(Object.keys(mine).sort()).toEqual(['customerId', 'customerName', 'remaining'])
  const before = await cashOf()
  expect((await request.post(`${API}/api/staff/debts/${c1.id}/payments`, { headers: S, data: { amount: 61, idempotencyKey: 'zz14-p0-' + unique } })).status()).toBe(400)
  const payKey = 'zz14-p1-' + unique
  expect((await request.post(`${API}/api/staff/debts/${c1.id}/payments`, { headers: S, data: { amount: 60, idempotencyKey: payKey } })).status()).toBe(201)
  expect((await request.post(`${API}/api/staff/debts/${c1.id}/payments`, { headers: S, data: { amount: 60, idempotencyKey: payKey } })).status()).toBeLessThan(300)
  expect(await cashOf()).toBe(before + 60)
  const after = await (await request.get(`${API}/api/staff/debts?search=${ask}`, { headers: S })).json()
  expect(after.items.some((d: { customerId: string }) => d.customerId === c1.id)).toBe(false) // settled customers are hidden

  // Worker withdrawal comes out of the drawer; staff cannot see balances; admin reverses with a reason
  // only the admin adds people; staff get 403 and can still list them
  expect((await request.post(`${API}/api/workers`, { headers: S, data: { name: 'ممنوع ' + unique } })).status()).toBe(403)
  const worker = await (await request.post(`${API}/api/workers`, { headers: A, data: { name: 'عامل ' + unique } })).json()
  expect((await request.get(`${API}/api/workers`, { headers: S })).status()).toBe(200)
  const cash0 = await cashOf()
  const wKey = 'zz14-w-' + unique
  const w = await request.post(`${API}/api/worker-withdrawals`, { headers: S, data: { workerId: worker.id, amount: 30, idempotencyKey: wKey } })
  expect(w.status()).toBe(201)
  const wRow = await w.json()
  expect((await request.post(`${API}/api/worker-withdrawals`, { headers: S, data: { workerId: worker.id, amount: 30, idempotencyKey: wKey } })).status()).toBeLessThan(300)
  expect(await cashOf()).toBe(cash0 - 30)
  expect((await request.get(`${API}/api/workers/balances`, { headers: S })).status()).toBe(403)
  expect((await request.put(`${API}/api/workers/${worker.id}/wage`, { headers: A, data: { monthlySalary: 4500, effectiveFrom: '2020-01-01' } })).status()).toBe(200)
  const month = new Date().toISOString().slice(0, 7)
  expect((await request.put(`${API}/api/workers/${worker.id}/days`, { headers: A, data: { month, daysWorked: 10 } })).status()).toBe(200)
  const bal = (await (await request.get(`${API}/api/workers/balances?month=${month}`, { headers: A })).json()).find((b: { workerId: string }) => b.workerId === worker.id)
  expect(bal.earned).toBe(1500) // helper without account: 10 admin-entered days = 10 shifts, 4500/30 x 10
  expect(bal.withdrawn).toBe(30)
  expect(bal.balance).toBe(1470)
  expect((await request.post(`${API}/api/worker-withdrawals/${wRow.id}/reverse`, { headers: S, data: { reason: 'x' } })).status()).toBe(403)
  expect((await request.post(`${API}/api/worker-withdrawals/${wRow.id}/reverse`, { headers: A, data: {} })).status()).toBe(400)
  expect((await request.post(`${API}/api/worker-withdrawals/${wRow.id}/reverse`, { headers: A, data: { reason: 'سجلت بالغلط' } })).status()).toBe(200)
  expect(await cashOf()).toBe(cash0)
  expect((await request.post(`${API}/api/worker-withdrawals/${wRow.id}/reverse`, { headers: A, data: { reason: 'مرة تانية' } })).status()).toBe(400)
})
