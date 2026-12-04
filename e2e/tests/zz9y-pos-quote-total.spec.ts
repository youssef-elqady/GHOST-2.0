import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// WIP branch only (F2 quote). Real API, throwaway DB (CI only).
// An ended session in the POS shows the server's quote total, and that is the total the invoice then carries.
const H = { 'X-GHOST-Request': '1' }

test('POS shows the server quote for an ended session and the invoice charges the same total', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const tok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })).json()).accessToken as string
  const S = { Authorization: `Bearer ${tok}`, ...H }
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json()
  const devices = await (await request.get(`${API}/api/devices`, { headers: S })).json() as { id: string; status: string; rates: { playType: string }[] }[]
  const device = devices.find((d) => d.status === 'Available' && d.rates.length > 0)
  expect(device, 'a free device with a rate is needed').toBeTruthy()
  const started = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: device!.id, playType: device!.rates[0].playType } })
  expect(started.status(), 'start session').toBeLessThan(300)
  const sessionId = (await started.json()).sessionId as string
  const products = await (await request.get(`${API}/api/products?status=Active`, { headers: S })).json() as { id: string; stockQuantity: number; trackStock: boolean }[]
  const product = products.find((p) => !p.trackStock || p.stockQuantity >= 1)
  expect(product, 'a sellable product is needed').toBeTruthy()
  const added = await request.post(`${API}/api/sessions/${sessionId}/items`, { headers: S, data: { productId: product!.id, quantity: 1 } })
  expect(added.status(), 'add item to the running session').toBeLessThan(300)
  const done = await request.post(`${API}/api/sessions/${sessionId}/complete`, { headers: S, data: { endShiftId: shift.id } })
  expect(done.status(), 'complete session').toBeLessThan(300)
  const apiQuote = await request.post(`${API}/api/sales/quote`, { headers: S, data: { shiftId: shift.id, items: [], sessionId } })
  expect(apiQuote.status(), 'quote endpoint').toBe(200)
  const quoted = await apiQuote.json() as { total: number; gamingAmount: number | null }

  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    await page.getByLabel(/ربط بجلسة منتهية/).selectOption(sessionId)
    const serverTotal = page.getByTestId('pos-server-total')
    await expect(serverTotal, 'the POS shows the server total').toBeVisible({ timeout: 15_000 })
    // The quote arrives from the server; wait for a real figure instead of reading a placeholder.
    await expect(serverTotal.locator('b')).toContainText(/[0-9٠-٩]/)
    // Read the figure however the screen formats it: Arabic-Indic or Persian digits, and the Arabic decimal separator.
    const raw = await serverTotal.innerText()
    const digits = raw
      .replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
      .replace(/[۰-۹]/g, (d) => String('۰۱۲۳۴۵۶۷۸۹'.indexOf(d)))
      .replace(/[٫،,]/g, '.')
    const firstNumber = /\d+(?:\.\d+)?/.exec(digits)
    expect(firstNumber, `the total shows a figure, and the screen said: ${raw}`).toBeTruthy()
    const shownTotal = Number(firstNumber![0])
    expect(shownTotal, 'the POS total equals the API quote').toBe(quoted.total)
    await expect(page.getByText(/لا يشمل وقت اللعب/), 'the old disclaimer is gone').toHaveCount(0)
    await page.screenshot({ path: 'test-results/zz9y-pos-quote-total.png', fullPage: true })
    await page.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
    await expect(page.getByText(/تم البيع/).first()).toBeVisible()
    const receiptText = await page.locator('.notice-bar', { hasText: /تم البيع/ }).first().innerText()
    const receiptDigits = receiptText
      .replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
      .replace(/[۰-۹]/g, (d) => String('۰۱۲۳۴۵۶۷۸۹'.indexOf(d)))
      .replace(/[٫،,]/g, '.')
    expect(receiptDigits.replace(/[^0-9.\n ]/g, ' '), 'the invoice total equals the quote shown before paying').toMatch(new RegExp(`(^|[^0-9.])${String(shownTotal).replace('.', '\\.')}(\\.0+)?([^0-9]|$)`))
  } finally { await ctx.close() }
})
