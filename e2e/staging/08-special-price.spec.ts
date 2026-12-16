import { expect, test } from '@playwright/test'
import { API, adminPage, pageReady, pw } from '../tests/support/helpers'
import { theOneOpenShift } from './support/day'
import { record } from './support/numbers'
import { noteMovement } from './support/day'

/**
 * Step 8 of the accepted day: the price the venue agreed with a regular, and a percentage discount.
 *
 * The special price is set on the screen the owner sets it on (/admin/special-prices, the row's own input and حفظ),
 * and then a sale to that customer with the special-price box ticked must bill the special price, not the shelf price.
 * The same test then takes 10% off a 100 invoice, so both discount kinds are read through the same reports.
 */
test('@slow a special price bills the agreed price, and a percentage discount takes its own share', async ({ browser, request }) => {
  test.setTimeout(300_000)
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  const { shift } = await theOneOpenShift(request)

  const name = `خاص ${Date.now()}`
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
    data: { shiftId: shift.id, supplierName: 'مورد قبول', invoiceReference: 'STG-P', idempotencyKey: `stg-p-${Date.now()}`, items: [{ productId: product.id, quantity: 5, unitCost: 40 }] },
  })
  expect(receipt.status()).toBeLessThan(300)

  // The special price is set where the owner sets it: the row for this product, then حفظ.
  await ap.goto('/admin/special-prices')
  await pageReady(ap)
  const row = ap.getByTestId('special-product-row').filter({ hasText: name })
  await row.getByLabel(`السعر الخاص لـ ${name}`).fill('70')
  await row.getByRole('button', { name: 'حفظ' }).click()
  await expect(ap.getByTestId('toast-region')).toContainText(/تم/)

  // The customer is created from the picker itself, then the sale is made with the special-price box ticked.
  await ap.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
  await ap.waitForTimeout(1500)
  await ap.getByLabel('بحث عن منتج أو باركود').fill(name)
  await ap.locator('.pos-card').filter({ hasText: name }).first().click()
  await ap.getByRole('button', { name: 'زيادة' }).click()
  await ap.getByLabel('اسم العميل').fill('عميل خاص')
  // The picker adds the customer itself: the add button carries the typed name (customer-picker.tsx:45), and the picked
  // state replaces the input once it exists (customer-picker.tsx:37).
  await ap.locator('button.customer-add').click()
  await expect(ap.locator('.customer-picked')).toContainText('عميل خاص')
  await ap.locator('.special-price-toggle input').check()
  await ap.getByLabel(/المبلغ المستلم من العميل/).fill('70')
  await ap.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
  await expect(ap.getByText(/تم البيع/).first()).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-08-special-price-sale.png', fullPage: true })
  noteMovement('in', 70, 'بيع بسعر خاص', 'sale-special-1', shift.id)

  const sales = await (await request.get(`${API}/api/sales?pageSize=5`, { headers: A })).json() as { items: { id: string; isSpecialPrice?: boolean; total: number; subtotal: number; discountAmount: number }[] }
  const special = sales.items.find((s) => s.isSpecialPrice)
  expect(special, 'the sale must be recorded as a special-price sale').toBeTruthy()
  // 70, not the shelf price of 100: the special price is the price, not a discount on top of it.
  expect(special!.total).toBe(70)
  record('special.total', 'api', special!.total)

  // A percentage discount on a 100 invoice takes 10.
  const pct = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: {
      shiftId: shift.id,
      items: [{ productId: product.id, quantity: 1 }],
      discount: { type: 'Percent', value: 10, reason: 'قبول' },
      amountReceived: 90,
      idempotencyKey: `stg-pct-${Date.now()}`,
    },
  })
  expect(pct.status(), `the percentage sale answered ${pct.status()}: ${(await pct.text()).slice(0, 200)}`).toBeLessThan(300)
  const pctBody = await pct.json() as { subtotal: number; discountAmount: number; total: number }
  expect(pctBody.discountAmount).toBe(10)
  expect(pctBody.total).toBe(pctBody.subtotal - 10)
  record('percent.discount', 'api', pctBody.discountAmount)
  noteMovement('in', pctBody.total, 'بيع بنسبة خصم', 'sale-percent-1', shift.id)
})
