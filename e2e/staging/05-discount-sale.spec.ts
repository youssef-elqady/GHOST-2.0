import { expect, test } from '@playwright/test'
import { API, adminPage, pageReady, pw } from '../tests/support/helpers'
import { assertScreenPeriod, theOneOpenShift } from './support/day'
import { moneyFromText, record, window } from './support/numbers'
import { noteMovement } from './support/day'

/**
 * Step 5 of the accepted day: a discount given at the counter, and the reports that have to explain it.
 *
 * The discount is made by the admin in the POS, because the counter only offers the discount field to an admin unless
 * the venue turns staff discounts on - the owner's rule, and not something this run should change. The invoice must
 * carry the discount as its own figure, and the profit and daily screens must show the row that explains the gap
 * between the activity columns and the recorded revenue.
 */
test('@slow an admin sells with a fixed discount and every report explains the gap', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  const { shift } = await theOneOpenShift(request)

  const name = `خصم ${Date.now()}`
  const { page: ap } = await adminPage(browser)
  await ap.goto('/admin/products')
  await pageReady(ap)
  await ap.getByRole('button', { name: 'إضافة منتج', exact: true }).click()
  const form = ap.getByRole('form', { name: 'إضافة منتج' })
  await form.getByLabel('الاسم').fill(name)
  await form.getByLabel('سعر البيع (ج.م)').fill('100')
  await form.getByRole('button', { name: 'إضافة' }).click()
  await expect(ap.getByTestId('toast-region')).toContainText('تمت إضافة المنتج')

  const products = await (await request.get(`${API}/api/products`, { headers: S })).json()
  const product = products.find((p: { name: string }) => p.name === name) as { id: string }
  const receipt = await request.post(`${API}/api/stock-receipts`, {
    headers: S,
    data: { shiftId: shift.id, supplierName: 'مورد قبول', invoiceReference: 'STG-D', idempotencyKey: `stg-d-${Date.now()}`, items: [{ productId: product.id, quantity: 3, unitCost: 40 }] },
  })
  expect(receipt.status()).toBeLessThan(300)

  // The admin at the counter: one unit at 100 with a fixed discount of 50 and a reason.
  await ap.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
  await ap.waitForTimeout(1500)
  await ap.getByLabel('بحث عن منتج أو باركود').fill(name)
  await ap.locator('.pos-card').filter({ hasText: name }).first().click()
  await ap.getByRole('button', { name: 'زيادة' }).click()
  await ap.getByLabel('الخصم (أدمن فقط)').selectOption('Fixed')
  await ap.getByLabel('القيمة', { exact: true }).fill('50')
  await ap.getByLabel('السبب (مطلوب)').fill('عميل دائم')
  await ap.getByLabel(/المبلغ المستلم من العميل/).fill('50')
  await ap.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
  await expect(ap.getByText(/تم البيع/).first()).toBeVisible()
  // 100 less the 50 discount: 50 stays in the drawer.
  noteMovement('in', 50, 'بيع بخصم', 'sale-discount-1', shift.id)
  await ap.screenshot({ path: 'test-results/staging-05-discounted-sale.png', fullPage: true })

  const { from, to } = window()
  const statement = (await (await request.get(`${API}/api/reports/profit?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`, { headers: A })).json()).statement as
    { discounts: number; grossRevenue: number; gamingRevenue: number; productRevenue: number }
  expect(statement.discounts).toBeGreaterThanOrEqual(50)
  expect(statement.grossRevenue).toBe(statement.gamingRevenue + statement.productRevenue - statement.discounts)
  record('period.discounts', 'api', statement.discounts, 'core')
  record('period.revenue', 'api', statement.grossRevenue, 'core')
  record('period.netProfit', 'api', (statement as unknown as { netProfit: number }).netProfit)

  // A discount above the limit is refused, and the refusal is a refusal: the invoice is not created and the reason is
  // named. Two limits, both hard and neither dependent on a setting: a percent above 100, and a fixed discount larger
  // than the subtotal.
  for (const [label, discount, expected] of [
    ['percent above 100', { type: 'Percent', value: 150, reason: 'قبول' }, 'cannot exceed 100'],
    ['fixed above the subtotal', { type: 'Fixed', value: 500, reason: 'قبول' }, 'cannot exceed the subtotal'],
  ] as const) {
    const refused = await request.post(`${API}/api/sales/checkout`, {
      headers: S,
      data: { shiftId: shift.id, items: [{ productId: product.id, quantity: 1 }], discount, amountReceived: 0, idempotencyKey: `stg-bad-discount-${label}-${Date.now()}` },
    })
    expect(refused.status(), `${label} answered ${refused.status()}: ${(await refused.text()).slice(0, 200)}`).toBeGreaterThanOrEqual(400)
    expect(await refused.text()).toContain(expected)
  }

  // The cap that matters is the one the settings carry, not a number written into the test. Set it to 10% and prove both
  // sides of it: 15% is refused because it is above what the owner allows, and exactly 10% is accepted.
  const setCap = await request.put(`${API}/api/settings/Sales:MaxProductDiscountPercent`, { headers: A, data: { value: '10' } })
  expect(setCap.status(), `setting the discount cap answered ${setCap.status()}: ${(await setCap.text()).slice(0, 200)}`).toBeLessThan(300)

  const overCap = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: { shiftId: shift.id, items: [{ productId: product.id, quantity: 1 }], discount: { type: 'Percent', value: 15, reason: 'قبول' }, amountReceived: 0, idempotencyKey: `stg-over-cap-${Date.now()}` },
  })
  expect(overCap.status(), `a 15% discount under a 10% cap answered ${overCap.status()}: ${(await overCap.text()).slice(0, 200)}`).toBeGreaterThanOrEqual(400)
  expect(await overCap.text(), 'the refusal must name the cap it broke').toContain('above the maximum allowed')

  const atCap = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: { shiftId: shift.id, items: [{ productId: product.id, quantity: 1 }], discount: { type: 'Percent', value: 10, reason: 'قبول' }, amountReceived: 90, idempotencyKey: `stg-at-cap-${Date.now()}` },
  })
  expect(atCap.status(), `a 10% discount at a 10% cap answered ${atCap.status()}: ${(await atCap.text()).slice(0, 200)}`).toBeLessThan(300)
  const atCapBody = await atCap.json() as { discountAmount: number; total: number }
  // 10% of 100 is 10, and the invoice exists: the cap is a limit, not a refusal of the limit itself.
  expect(atCapBody.discountAmount).toBe(10)
  expect(atCapBody.total).toBe(90)
  noteMovement('in', atCapBody.total, 'بيع على السقف', 'sale-cap-1', shift.id)

  await ap.goto('/admin/profit')
  await assertScreenPeriod(ap, 'the profit screen')
  // A real picture of the screen, from the real stack. The owner reads these to see what the venue actually shows, so a
  // render with made-up data would be worse than no picture at all.
  await ap.screenshot({ path: 'test-results/staging-screen-profit.png', fullPage: true })
  // The profit page's expenses line is built from the cash ledger, not from the expense ledger the expenses screen
  // counts, so it is read from both sources and printed. A difference here is not a failure and not a pass: the run
  // says what each side said and leaves the two definitions on the record.
  record('period.expenses.profit', 'api', (statement as unknown as { operatingExpenses: number }).operatingExpenses, 'diverge')
  record('period.expenses.profit', 'ui', moneyFromText(await ap.getByTestId('profit-line-expenses').locator('td').nth(3).innerText()), 'diverge')
  await pageReady(ap)
  await expect(ap.getByTestId('profit-line-discounts')).toBeVisible()
  await expect(ap.getByTestId('profit-does-not-reconcile')).toHaveCount(0)
  // The same three figures read off the screen, so the report can compare what the owner sees with what the API said
  // and what the database holds. A figure that is only in two of the three is not accepted.
  const discountCells = ap.getByTestId('profit-line-discounts').locator('td')
  const profitDiscount = moneyFromText(await discountCells.nth(3).innerText())
  record('period.discounts', 'ui', profitDiscount, 'core')
  record('period.netProfit', 'ui', moneyFromText(await ap.getByTestId('profit-net').innerText()))
  await ap.screenshot({ path: 'test-results/staging-05-profit-discount-row.png', fullPage: true })

  await ap.goto('/admin/reports')
  await assertScreenPeriod(ap, 'the daily report screen')
  await ap.screenshot({ path: 'test-results/staging-screen-reports.png', fullPage: true })
  await pageReady(ap)
  await expect(ap.getByTestId('daily-revenue-formula')).toBeVisible()
  await expect(ap.getByRole('columnheader', { name: 'خصومات' })).toBeVisible()
  // The revenue the venue recorded is the daily table's own column - the one that is after the discount. The activity
  // lines on the profit page are before it, so reading revenue from there would compare two different definitions.
  // One day of window, so the table must carry exactly one row: reading "the last row" would read whatever a second day
  // happened to leave at the bottom, which is how a report ends up comparing a figure nobody meant to compare.
  const rows = ap.locator('table.admin-data-table tbody tr')
  await expect(rows, 'the daily table must carry exactly one row for the one-day window').toHaveCount(1)
  const todayRow = rows.first()
  record('period.revenue', 'ui', moneyFromText(await todayRow.locator('td').last().innerText()), 'core')
  // The discount column on the same row, so the sign and the meaning are read where the owner reads them. A discount is
  // a positive amount that is taken off the invoice, not a negative revenue hidden inside a total: the two places on the
  // screen must show the same number with the same sign, and it must be above zero (there were two discounted sales).
  const dailyDiscount = moneyFromText(await todayRow.locator('td').nth(4).innerText())
  record('period.discounts.daily', 'ui', dailyDiscount)
  expect(dailyDiscount, 'the daily column and the profit row must carry the same discount').toBe(profitDiscount)
  expect(dailyDiscount, 'a discount is a positive amount taken off, not a negative number').toBeGreaterThan(0)
  await ap.screenshot({ path: 'test-results/staging-05-daily-columns.png', fullPage: true })
})
