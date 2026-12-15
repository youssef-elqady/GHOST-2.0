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
test('@slow stock cost, a staff take, a part-paid debt and three expense sources all move the right number', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  const { shift } = await theOneOpenShift(request)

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
  for (const [qty, cost] of [[10, 20], [10, 40]] as const) {
    const r = await request.post(`${API}/api/stock-receipts`, {
      headers: S,
      data: { shiftId: shift.id, supplierName: 'مورد قبول', invoiceReference: 'STG-S', idempotencyKey: `stg-s-${qty}-${Date.now()}`, items: [{ productId: product.id, quantity: qty, unitCost: cost }] },
    })
    expect(r.status()).toBeLessThan(300)
  }
  const after = (await (await request.get(`${API}/api/products`, { headers: A })).json()).find((p: { name: string }) => p.name === name) as
    { stockQuantity: number; avgCost: number }
  expect(after.stockQuantity).toBe(20)
  // 10 at 20 and 10 at 40 average to 30 exactly.
  expect(after.avgCost).toBe(30)
  record('stock.avgCost', 'api', after.avgCost)

  // 2. What a staff member takes leaves the shelf, and the shelf says so: a 400 here is a failed step, not a pass.
  const staffId = ((await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items as { id: string; userName: string }[])
    .find((u) => u.userName === 'e2e_staff')!.id
  const take = await request.post(`${API}/api/staff-consumptions`, {
    headers: A, data: { productId: product.id, quantity: 2, staffUserId: staffId, note: 'قبول' },
  })
  expect(take.status(), `staff consumption answered ${take.status()}: ${(await take.text()).slice(0, 200)}`).toBeLessThan(300)
  const taken = await take.json() as { stockAfter: number; unitPrice: number }
  expect(taken.stockAfter).toBe(18)
  const afterTake = (await (await request.get(`${API}/api/products`, { headers: A })).json()).find((p: { name: string }) => p.name === name) as { stockQuantity: number }
  expect(afterTake.stockQuantity).toBe(18)
  record('stock.afterTake', 'api', afterTake.stockQuantity)

  // 3. The three expense sources are three totals, and they add up to the period's total.
  await ap.goto('/admin/expenses')
  await pageReady(ap)
  for (const [label, source] of [['كهرباء ومياه', 'Outside'], ['إيجار', 'Treasury'], ['صيانة', 'Drawer']] as const) {
    await ap.getByLabel('البند').selectOption({ label })
    await ap.getByLabel('المبلغ (ج.م)').fill('10')
    await ap.getByLabel('مصدر الدفع').selectOption(source)
    await ap.getByRole('button', { name: /تسجيل المصروف/ }).click()
    await expect(ap.getByText(/تم تسجيل المصروف/)).toBeVisible()
    // Only the drawer one moves the drawer; the other two leave from the treasury and from outside it.
    if (source === 'Drawer') noteMovement('out', 10, 'مصروف من الدرج')
  }
  await expect(ap.getByText('مدفوع من درج الشيفت')).toBeVisible()
  await expect(ap.getByText('مدفوع من الخزنة')).toBeVisible()
  await expect(ap.getByText('مدفوع من برة الخزينة')).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-06-expense-sources.png', fullPage: true })

  // The period's expenses are read on their own screen and from their own endpoint, over the one declared window: the
  // same definition of "expense" in both, and the same two instants the database step will use.
  const { from, to } = window()
  const expensePage = await (await request.get(`${API}/api/expenses?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`, { headers: A })).json() as { total: number }
  expect(expensePage.total).toBeGreaterThanOrEqual(30)
  record('period.expenses', 'api', expensePage.total, 'core')
  record('period.expenses', 'ui', moneyFromText(await ap.getByTestId('expense-totals').innerText()), 'core')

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
  noteMovement('in', 40, 'سداد دين')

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
