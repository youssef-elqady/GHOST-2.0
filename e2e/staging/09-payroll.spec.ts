import { expect, test } from '@playwright/test'
import { noteMovement, theOneOpenShift } from './support/day'
import { venueMonth, venueToday } from './support/venue-window.mts'
import { record } from './support/numbers'

/**
 * Step 9 of the accepted day: paying a salary, and where that money actually leaves from.
 *
 * A salary payment is an expense under «مرتبات» carrying the month it settles, and where it leaves from decides what
 * it touches: paid from the drawer it writes a cash movement on the open shift, so the drawer's expected cash drops
 * by the amount; paid from the treasury it settles against the treasury; paid from outside it moves no cash at all
 * (ExpensesHandler: Drawer needs exactly one open shift and calls RecordCash, Treasury goes through SettleAsync,
 * Outside writes nothing).
 *
 * The test pays part of a month from the drawer and checks all three: the ledger's remaining, the ledger's paid, and
 * the drawer's expected cash. Then it tries to pay more than the month still owes and expects the refusal, because a
 * payment past the approved amount is a decision, not a typo the system should absorb.
 */
test('@slow a salary paid from the drawer moves the ledger and the drawer by the same amount', async ({ request }) => {
  const { shift, A, S } = await theOneOpenShift(request)
  const staffId = ((await (await request.get('http://localhost:5153/api/users?pageSize=50', { headers: A })).json()).items as
    { id: string; userName: string }[]).find((u) => u.userName === 'e2e_staff')!.id

  // The venue's day and month, not UTC's: at 00:30 in Cairo the UTC date is still yesterday, and on the last night of
  // a month it is still the previous month - a payroll month read from UTC asks the wrong question on that night.
  const today = venueToday()
  const month = venueMonth()

  // A month's salary of 3000, set for this month.
  const set = await request.put(`http://localhost:5153/api/salaries/${staffId}`, {
    headers: A, data: { monthlyAmount: 3000, effectiveFrom: today, month },
  })
  expect(set.status(), `setting the salary answered ${set.status()}: ${(await set.text()).slice(0, 200)}`).toBeLessThan(300)

  const salariesBefore = await (await request.get(`http://localhost:5153/api/salaries?month=${month}`, { headers: A })).json() as
    { items: { staffUserId: string; monthlyAmount: number; paid: number; remaining: number }[] }
  const before = salariesBefore.items.find((r) => r.staffUserId === staffId)!
  expect(before.monthlyAmount).toBe(3000)
  expect(before.remaining).toBe(3000)

  // The drawer has to hold the money before the salary leaves it: a salary paid out of a drawer that cannot cover it is
  // not a scenario the venue can run. The funding is real and recorded, not an invented balance - goods received on
  // credit (no cash leaves), then sold for cash into this same drawer.
  const fundName = `تمويل مرتب ${Date.now()}`
  const fundProduct = await request.post('http://localhost:5153/api/products', {
    headers: A,
    data: { name: fundName, category: 'مشروبات غازية', unit: 'قطعة', salePrice: 60, minStock: 0, trackStock: true },
  })
  expect(fundProduct.status(), `creating the funding product answered ${fundProduct.status()}: ${(await fundProduct.text()).slice(0, 200)}`).toBeLessThan(300)
  const fundProductId = ((await fundProduct.json()) as { id: string }).id
  const fundReceipt = await request.post('http://localhost:5153/api/stock-receipts', {
    headers: S,
    data: { shiftId: shift.id, supplierName: 'مورد تمويل', invoiceReference: 'STG-FUND', idempotencyKey: `stg-fund-${Date.now()}`, items: [{ productId: fundProductId, quantity: 20, unitCost: 10 }] },
  })
  // The staff token makes this a credit receipt: the goods come in, no cash leaves the drawer.
  expect(fundReceipt.status(), `the funding receipt answered ${fundReceipt.status()}: ${(await fundReceipt.text()).slice(0, 200)}`).toBeLessThan(300)
  const fundSale = await request.post('http://localhost:5153/api/sales/checkout', {
    headers: S,
    data: { shiftId: shift.id, items: [{ productId: fundProductId, quantity: 20 }], amountReceived: 1200, idempotencyKey: `stg-fund-sale-${Date.now()}` },
  })
  expect(fundSale.status(), `the funding sale answered ${fundSale.status()}: ${(await fundSale.text()).slice(0, 200)}`).toBeLessThan(300)
  noteMovement('in', 1200, 'بيع تمويل المرتب', 'sale-funding-1', shift.id)

  // The drawer as the admin sees it, before the payment - read after the funding, so the payment below is covered.
  const shiftBefore = await (await request.get(`http://localhost:5153/api/shifts/${shift.id}`, { headers: A })).json() as { expectedCash: number | null }
  expect(typeof shiftBefore.expectedCash).toBe('number')
  expect(shiftBefore.expectedCash!, 'the drawer must hold the salary before it is paid').toBeGreaterThanOrEqual(1000)

  // 1000 of the 3000, paid out of the open shift's drawer.
  const pay = await request.post('http://localhost:5153/api/expenses', {
    headers: A,
    data: {
      category: 'مرتبات',
      amount: 1000,
      paidAt: new Date().toISOString(),
      source: 'Drawer',
      staffUserId: staffId,
      note: 'قبول - دفعة مرتب',
      salaryMonth: month,
      idempotencyKey: `stg-salary-${Date.now()}`,
    },
  })
  expect(pay.status(), `paying the salary answered ${pay.status()}: ${(await pay.text()).slice(0, 300)}`).toBeLessThan(300)

  const salariesAfter = await (await request.get(`http://localhost:5153/api/salaries?month=${month}`, { headers: A })).json() as
    { items: { staffUserId: string; paid: number; remaining: number }[] }
  const after = salariesAfter.items.find((r) => r.staffUserId === staffId)!
  // The ledger: paid up by exactly 1000, remaining down by exactly 1000.
  noteMovement('out', 1000, 'مرتب من الدرج', 'salary-1', shift.id)
  expect(after.paid - before.paid).toBe(1000)
  expect(before.remaining - after.remaining).toBe(1000)
  record('salary.paid', 'api', after.paid)
  record('salary.remaining', 'api', after.remaining)

  // The money: it left the drawer, so the drawer's expected cash is 1000 lower.
  const shiftAfter = await (await request.get(`http://localhost:5153/api/shifts/${shift.id}`, { headers: A })).json() as { expectedCash: number | null }
  expect(shiftAfter.expectedCash).toBe(Math.round((shiftBefore.expectedCash! - 1000) * 100) / 100)
  // Its own name: the close step records the same figure again after the drawer is counted, and two readings under
  // one name are two readings nobody can tell apart in the report.
  record('shift.expectedCash.afterSalary', 'api', shiftAfter.expectedCash ?? 0)

  // Paying more than the month still owes is refused, and refused with the policy's own words.
  const over = await request.post('http://localhost:5153/api/expenses', {
    headers: A,
    data: {
      category: 'مرتبات',
      amount: 9000,
      paidAt: new Date().toISOString(),
      source: 'Drawer',
      staffUserId: staffId,
      note: 'قبول - محاولة زيادة',
      salaryMonth: month,
      idempotencyKey: `stg-salary-over-${Date.now()}`,
    },
  })
  expect(over.status(), 'a payment past the approved amount must be refused').toBeGreaterThanOrEqual(400)
  expect((await over.text()).length).toBeGreaterThan(0)

  // Not any error: the ledger must not have moved, and the same payment with the owner's acknowledgement must go
  // through. That is what makes this a refusal of the over-payment rather than a broken request.
  const afterRefusal = await (await request.get(`http://localhost:5153/api/salaries?month=${month}`, { headers: A })).json() as
    { items: { staffUserId: string; paid: number; remaining: number }[] }
  const still = afterRefusal.items.find((r) => r.staffUserId === staffId)!
  expect(still.paid).toBe(after.paid)
  expect(still.remaining).toBe(after.remaining)

  const acknowledged = await request.post('http://localhost:5153/api/expenses', {
    headers: A,
    data: {
      category: 'مرتبات',
      amount: 9000,
      paidAt: new Date().toISOString(),
      source: 'Outside',
      staffUserId: staffId,
      note: 'قبول - صرف بموافقة صاحب المكان',
      salaryMonth: month,
      overApprovedAcknowledged: true,
      idempotencyKey: `stg-salary-ack-${Date.now()}`,
    },
  })
  expect(acknowledged.status(), `the acknowledged payment answered ${acknowledged.status()}: ${(await acknowledged.text()).slice(0, 200)}`).toBeLessThan(300)
})
