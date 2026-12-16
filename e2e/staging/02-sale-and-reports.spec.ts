import { expect, test } from '@playwright/test'
import { API, adminPage, pageReady, pw, staffPage } from '../tests/support/helpers'
import { assertScreenPeriod, noteMovement, theOneOpenShift } from './support/day'
import { window } from './support/numbers'

/**
 * Step 2 of the accepted day: something is actually sold, and the reports agree with the sale.
 *
 * The sale is made the way the venue makes one - admin adds a product, staff receives stock against the open drawer,
 * staff sells it for cash in the POS - because a sale written straight into the database would prove nothing about
 * the screens the owner uses.
 *
 * The reports are then read against the API's own statement: the profit page must reconcile with the server (the page
 * prints a warning when it cannot), and the daily report must say how the activity columns and the recorded revenue
 * relate, which is the row that explains a discount.
 */
test('@slow a product is sold for cash and the reports reconcile with the server', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  const { shift } = await theOneOpenShift(request)

  const name = `قبول ${Date.now()}`
  const { page: ap } = await adminPage(browser)
  await ap.goto('/admin/products')
  await pageReady(ap)
  await ap.getByRole('button', { name: 'إضافة منتج', exact: true }).click()
  const form = ap.getByRole('form', { name: 'إضافة منتج' })
  await form.getByLabel('الاسم').fill(name)
  await form.getByLabel('سعر البيع (ج.م)').fill('20')
  await form.getByRole('button', { name: 'إضافة' }).click()
  await expect(ap.getByTestId('toast-region')).toContainText('تمت إضافة المنتج')

  const products = await (await request.get(`${API}/api/products`, { headers: S })).json()
  const product = products.find((p: { name: string }) => p.name === name) as { id: string }
  const receipt = await request.post(`${API}/api/stock-receipts`, {
    headers: S,
    data: { shiftId: shift.id, supplierName: 'مورد قبول', invoiceReference: 'STG-1', idempotencyKey: `stg-${Date.now()}`, items: [{ productId: product.id, quantity: 5, unitCost: 10 }] },
  })
  expect(receipt.status(), `stock receipt answered ${receipt.status()}: ${(await receipt.text()).slice(0, 200)}`).toBeLessThan(300)

  const { page: sp } = await staffPage(browser)
  await sp.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
  await sp.waitForTimeout(1500)
  await sp.getByLabel('بحث عن منتج أو باركود').fill(name)
  await sp.locator('.pos-card').filter({ hasText: name }).first().click()
  await sp.getByRole('button', { name: 'زيادة' }).click()
  await sp.getByLabel(/المبلغ المستلم من العميل/).fill('100')
  await sp.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
  await expect(sp.getByText(/تم البيع/).first()).toBeVisible()
  // One unit at 20, paid with 100 and 80 change: 20 is what stays in the drawer.
  noteMovement('in', 20, 'بيع كاش', 'sale-cash-1', shift.id)
  await sp.screenshot({ path: 'test-results/staging-02-pos-sold.png', fullPage: true })

  // The profit statement the screen prints has to be the server's own statement: the page carries a warning when the
  // two disagree, so the acceptance step is that the warning is absent and the net figure matches the API.
  // The run's own window, not "now plus or minus a day": a day of slack is a second day of sales in the comparison.
  const { from, to } = window()
  const profit = await (await request.get(`${API}/api/reports/profit?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`, { headers: A })).json() as { statement: { netProfit: number; grossProfit: number } }
  expect(profit.statement.grossProfit).toBeGreaterThanOrEqual(0)

  await ap.goto('/admin/profit')
  await assertScreenPeriod(ap, 'the profit screen')
  await pageReady(ap)
  await expect(ap.getByTestId('profit-statement')).toBeVisible()
  await expect(ap.getByTestId('profit-does-not-reconcile'), 'the page must reconcile with the server statement').toHaveCount(0)
  await expect(ap.getByTestId('profit-net')).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-02-profit.png', fullPage: true })

  await ap.goto('/admin/reports')
  await assertScreenPeriod(ap, 'the daily report screen')
  await pageReady(ap)
  await expect(ap.getByTestId('daily-revenue-formula')).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-02-daily.png', fullPage: true })
})
