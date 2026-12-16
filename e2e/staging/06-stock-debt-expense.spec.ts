import { expect, test } from '@playwright/test'
import { API, adminPage, pageReady, pw, staffPage } from '../tests/support/helpers'
import { theOneOpenShift } from './support/day'
import { moneyFromText, record, window } from './support/numbers'
import { noteMovement } from './support/day'

/**
 * Step 6 of the accepted day: stock, what staff take, a debt, and money going out of three different places.
 *
 * Each figure is read back from the API as well as the screen, because the screen is the thing being checked: a
 * receipt at a new cost has to move the average cost, a take has to leave the shelf, a part payment has to move the
 * remaining by exactly the amount paid, and the three expense sources have to be three separate totals.
 */
test('@slow stock cost, a staff take, a part-paid debt and every drawer movement move the right number', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  const { shift } = await theOneOpenShift(request)

  const staffId = ((await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items as { id: string; userName: string }[])
    .find((u) => u.userName === 'e2e_staff')!.id
  const supplierBalance = async (headers: Record<string, string>, supplier: string) => {
    const page = (await (await request.get(`${API}/api/supplier-payments/balances`, { headers })).json()) as { items: { name: string; balance: number }[] }
    return page.items.find((i) => i.name === supplier)?.balance ?? 0
  }

  // 1. A product received twice at two costs: the average cost must land between them, not stay at the first one.
  const name = `مخزون ${Date.now()}`
  const { page: ap } = await adminPage(browser)
  await ap.goto('/admin/products')
  await pageReady(ap)
  await ap.getByRole('button', { name: 'إضافة منتج', exact: true }).click()
  const form = ap.getByRole('form', { name: 'إضافة منتج' })
  await form.getByLabel('الاسم').fill(name)
  await form.getByLabel('سعر البيع (ج.م)').fill('60')
  await form.getByRole('button', { name: 'إضافة' }).click()
  await expect(ap.getByTestId('toast-region')).toContainText('تمت إضافة المنتج')

  const products = await (await request.get(`${API}/api/products`, { headers: S })).json()
  const product = products.find((p: { name: string }) => p.name === name) as { id: string }
  // A receipt on credit is not a cash expense and not a drawer movement: the goods come in, the shop owes the supplier,
  // and the drawer is exactly where it was. Read before and after, so "no movement" is proved rather than assumed.
  const drawerBeforeCredit = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  const owedBeforeCredit = await supplierBalance(A, 'مورد قبول')
  for (const [qty, cost] of [[10, 20], [10, 40]] as const) {
    const r = await request.post(`${API}/api/stock-receipts`, {
      headers: S,
      data: { shiftId: shift.id, supplierName: 'مورد قبول', invoiceReference: 'STG-S', idempotencyKey: `stg-s-${qty}-${Date.now()}`, items: [{ productId: product.id, quantity: qty, unitCost: cost }] },
    })
    expect(r.status()).toBeLessThan(300)
  }
  const drawerAfterCredit = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  // Nothing left the drawer, and nothing was recorded on it: the two receipts are 600 of goods on credit.
  expect(drawerAfterCredit.expectedCash, 'a credit receipt must not move the drawer').toBe(drawerBeforeCredit.expectedCash)
  expect(await supplierBalance(A, 'مورد قبول'), 'a credit receipt must raise what the shop owes').toBe(Math.round((owedBeforeCredit + 600) * 100) / 100)

  const after = (await (await request.get(`${API}/api/products`, { headers: A })).json()).find((p: { name: string }) => p.name === name) as
    { stockQuantity: number; avgCost: number }
  expect(after.stockQuantity).toBe(20)
  // 10 at 20 and 10 at 40 average to 30 exactly.
  expect(after.avgCost).toBe(30)
  record('stock.avgCost', 'api', after.avgCost)

  // 2. What a staff member takes leaves the shelf, and the shelf says so: a 400 here is a failed step, not a pass.
  const take = await request.post(`${API}/api/staff-consumptions`, {
    headers: A, data: { productId: product.id, quantity: 2, staffUserId: staffId, note: 'قبول' },
  })
  expect(take.status(), `staff consumption answered ${take.status()}: ${(await take.text()).slice(0, 200)}`).toBeLessThan(300)
  const taken = await take.json() as { stockAfter: number; unitPrice: number }
  expect(taken.stockAfter).toBe(18)
  const afterTake = (await (await request.get(`${API}/api/products`, { headers: A })).json()).find((p: { name: string }) => p.name === name) as { stockQuantity: number }
  expect(afterTake.stockQuantity).toBe(18)
  record('stock.afterTake', 'api', afterTake.stockQuantity)

  // 3. A normal expense is paid from the open shift's drawer, and from nowhere else (owner's rule, 16 Dec 2026): no
  //    outside purse, no treasury. The drawer it comes out of is the drawer the close step counts.
  await ap.goto('/admin/expenses')
  await pageReady(ap)
  await ap.getByLabel('البند').selectOption({ label: 'صيانة' })
  await ap.getByLabel('المبلغ (ج.م)').fill('30')
  await ap.getByLabel('مصدر الدفع').selectOption('Drawer')
  await ap.getByRole('button', { name: /تسجيل المصروف/ }).click()
  await expect(ap.getByText(/تم تسجيل المصروف/)).toBeVisible()
  noteMovement('out', 30, 'مصروف من الدرج', 'expense-1', shift.id)
  await expect(ap.getByText('مدفوع من درج الشيفت')).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-06-expense-drawer.png', fullPage: true })

  // More than the drawer holds is refused, not recorded as a negative drawer.
  const drawerBefore = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  const overAmount = Math.round((drawerBefore.expectedCash + 1000) * 100) / 100
  const overExpense = await request.post(`${API}/api/expenses`, {
    headers: A,
    data: { category: 'صيانة', amount: overAmount, paidAt: new Date().toISOString(), source: 'Drawer', note: 'أكثر من الدرج', idempotencyKey: `stg-over-expense-${Date.now()}` },
  })
  expect(overExpense.status(), `an expense larger than the drawer answered ${overExpense.status()}: ${(await overExpense.text()).slice(0, 200)}`).toBeGreaterThanOrEqual(400)
  expect(await overExpense.text()).toContain('drawer')

  // A withdrawal leaves the same drawer, and one larger than the drawer is refused the same way.
  const withdrawal = await request.post(`${API}/api/shifts/${shift.id}/cash/withdrawals`, {
    headers: A, data: { amount: 50, category: 'Advance', beneficiaryUserId: staffId, reason: 'سلفة قبول' },
  })
  expect(withdrawal.status(), `the withdrawal answered ${withdrawal.status()}: ${(await withdrawal.text()).slice(0, 200)}`).toBeLessThan(300)
  noteMovement('out', 50, 'مسحوبة من الدرج', 'withdrawal-1', shift.id)
  const drawerAfterWithdrawal = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  expect(Math.round((drawerBefore.expectedCash - drawerAfterWithdrawal.expectedCash) * 100) / 100).toBe(80)
  const overWithdrawal = await request.post(`${API}/api/shifts/${shift.id}/cash/withdrawals`, {
    headers: A, data: { amount: Math.round((drawerAfterWithdrawal.expectedCash + 1000) * 100) / 100, category: 'Advance', beneficiaryUserId: staffId, reason: 'أكثر من الدرج' },
  })
  expect(overWithdrawal.status(), 'a withdrawal larger than the drawer must be refused').toBeGreaterThanOrEqual(400)
  expect(await overWithdrawal.text()).toContain('drawer')

  // 3b. A supplier purchase has exactly two paths, and they differ on the drawer: cash leaves it now, credit does not
  //     and becomes what the shop owes the supplier.
  const supplier = 'مورد قبول'
  const creditBalance = await supplierBalance(A, supplier)
  // The two receipts above were posted with the staff token, so they are on credit: 10 x 20 + 10 x 40 = 600 owed.
  expect(creditBalance).toBe(600)

  const drawerBeforeCashPurchase = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  const cashReceipt = await request.post(`${API}/api/stock-receipts`, {
    headers: A,
    data: { shiftId: shift.id, supplierName: supplier, invoiceReference: 'STG-CASH', paymentTerms: 'PaidInCash', idempotencyKey: `stg-cash-${Date.now()}`, items: [{ productId: product.id, quantity: 1, unitCost: 100 }] },
  })
  expect(cashReceipt.status(), `the cash receipt answered ${cashReceipt.status()}: ${(await cashReceipt.text()).slice(0, 200)}`).toBeLessThan(300)
  noteMovement('out', 100, 'شراء مورد نقدًا', 'receipt-cash-1', shift.id)
  const drawerAfterCashPurchase = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  // Cash out of the drawer, and the supplier's balance untouched: the money is already paid.
  expect(Math.round((drawerBeforeCashPurchase.expectedCash - drawerAfterCashPurchase.expectedCash) * 100) / 100).toBe(100)
  expect(await supplierBalance(A, supplier)).toBe(creditBalance)

  // The settlement is a separate operation: money out of the drawer, and the supplier's balance down by exactly that.
  const settlement = await request.post(`${API}/api/supplier-payments`, {
    headers: A, data: { supplierName: supplier, amount: 100, paidAt: new Date().toISOString(), source: 'Drawer', note: 'سداد مورد قبول', idempotencyKey: `stg-suppay-${Date.now()}` },
  })
  expect(settlement.status(), `the supplier payment answered ${settlement.status()}: ${(await settlement.text()).slice(0, 200)}`).toBeLessThan(300)
  noteMovement('out', 100, 'سداد مورد', 'supplier-payment-1', shift.id)
  const drawerAfterSettlement = (await (await request.get(`${API}/api/shifts/${shift.id}`, { headers: A })).json()) as { expectedCash: number }
  expect(Math.round((drawerAfterCashPurchase.expectedCash - drawerAfterSettlement.expectedCash) * 100) / 100).toBe(100)
  expect(await supplierBalance(A, supplier)).toBe(creditBalance - 100)

  // 4. A debt of 100, then 40 paid: the remaining is 60 and the period's outstanding drops by exactly 40.
  const outstandingBefore = ((await (await request.get(`${API}/api/debts`, { headers: A })).json()) as { outstanding: number }).outstanding
  const debtSale = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: {
      shiftId: shift.id,
      items: [{ productId: product.id, quantity: 1 }],
      amountReceived: 0,
      allowDebt: true,
      customerName: 'عميل قبول',
      idempotencyKey: `stg-debt-${Date.now()}`,
    },
  })
  expect(debtSale.status(), `the debt sale answered ${debtSale.status()}: ${(await debtSale.text()).slice(0, 200)}`).toBeLessThan(300)
  const debtSaleBody = await debtSale.json() as { id: string; total: number; debtAmount: number }
  expect(debtSaleBody.debtAmount).toBe(debtSaleBody.total)

  const paid = await request.post(`${API}/api/debts/${debtSaleBody.id}/payments`, {
    headers: A, data: { amount: 40, idempotencyKey: `stg-pay-${Date.now()}` },
  })
  expect(paid.status(), `the debt payment answered ${paid.status()}: ${(await paid.text()).slice(0, 200)}`).toBeLessThan(300)
  // A debt payment goes into the open shift's drawer (the debts screen says so), so it is cash in for the close step.
  noteMovement('in', 40, 'سداد دين', 'debt-payment-1', shift.id)

  const debtAfter = await (await request.get(`${API}/api/debts/${debtSaleBody.id}`, { headers: A })).json() as { remaining: number }
  expect(debtAfter.remaining).toBe(Math.round((debtSaleBody.debtAmount - 40) * 100) / 100)
  const outstandingAfter = ((await (await request.get(`${API}/api/debts`, { headers: A })).json()) as { outstanding: number }).outstanding
  expect(Math.round((outstandingBefore - outstandingAfter) * 100) / 100).toBe(40)
  record('debt.remaining', 'api', debtAfter.remaining)

  await ap.goto('/admin/debts')
  await pageReady(ap)
  await expect(ap.getByTestId('debt-total')).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-06-debts.png', fullPage: true })
})
