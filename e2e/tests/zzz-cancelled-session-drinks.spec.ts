import { expect, test } from '@playwright/test'
import { API, openShiftWithDrawer, pw, staffPage, settle } from './support/helpers'

// Owner, 6 Dec 2026: "a cancelled session must not cancel the drinks - move them to the drinks-only page, without a
// session, the same drinks that were with the session". Real API, throwaway DB (CI only).
const H = { 'X-GHOST-Request': '1' }

test('a cancelled session keeps its drinks on the till, and charging them there moves stock once', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const adminTok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${adminTok}`, ...H }
  const staffTok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })).json()).accessToken as string
  const S = { Authorization: `Bearer ${staffTok}`, ...H }

  const today = new Date().toISOString().slice(0, 10)
  // A day and an open shift, whichever earlier specs left behind: the drinks are charged on a till, so a shift must be open.
  await request.post(`${API}/api/business-days`, { data: { businessDate: today }, headers: A })
  await request.post(`${API}/api/business-days/ensure-open`, { headers: S })
  await openShiftWithDrawer(request, S, A)
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json() as { id: string }

  // A drink of its own, priced and in stock, so the movement can be counted exactly.
  const name = `E2E Carried Cola ${Date.now()}`
  const created = await request.post(`${API}/api/products`, { headers: A, data: { name, barcode: null, sku: null, category: 'مشروبات', unit: 'can', salePrice: 20, minStock: 0, warningStock: 0, trackStock: true } })
  expect(created.status(), `create product: ${await created.text()}`).toBeLessThan(300)
  const product = await created.json() as { id: string }
  // A purchase movement is Admin-only (the staff till records receipts through /api/stock-receipts), so the shop's own
  // admin stocks the drink and the rest of the spec plays on the staff till.
  const received = await request.post(`${API}/api/products/${product.id}/movements`, { headers: A, data: { type: 'Purchase', quantity: 5, unitCost: 10, shiftId: shift.id, reason: 'E2E stock' } })
  expect(received.status(), `receive stock: ${await received.text()}`).toBeLessThan(300)

  const devices = await (await request.get(`${API}/api/devices`, { headers: S })).json() as { id: string; status: string; rates: { playType: string }[] }[]
  const device = devices.find((d) => d.status === 'Available' && d.rates.length > 0)
  expect(device, 'a free device with a rate is needed').toBeTruthy()
  const started = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: device!.id, playType: device!.rates[0].playType } })
  expect(started.status(), `start session: ${await started.text()}`).toBeLessThan(300)
  const sessionId = (await started.json()).sessionId as string
  const added = await request.post(`${API}/api/sessions/${sessionId}/items`, { headers: S, data: { productId: product.id, quantity: 2 } })
  expect(added.status(), `add the drinks to the session: ${await added.text()}`).toBeLessThan(300)

  // Nothing has left stock yet: a drink on a session is unpriced and undeducted until it is invoiced.
  const beforeCancel = await (await request.get(`${API}/api/products?includeIngredients=true`, { headers: S })).json() as { id: string; stockQuantity: number }[]
  expect(beforeCancel.find((p) => p.id === product.id)?.stockQuantity, 'stock before the cancellation').toBe(5)

  const cancelled = await request.post(`${API}/api/sessions/${sessionId}/cancel`, { headers: S, data: { endShiftId: shift.id, reason: 'ChangedMind', details: null } })
  expect(cancelled.status(), `cancel session: ${await cancelled.text()}`).toBeLessThan(300)

  // The cancellation keeps its record and frees the device; the drinks are now waiting on the till.
  const session = await (await request.get(`${API}/api/sessions/${sessionId}`, { headers: S })).json() as { status: string }
  expect(session.status, 'the cancellation is recorded').toBe('Cancelled')
  const carried = await (await request.get(`${API}/api/sessions/carried`, { headers: S })).json() as { itemId: string; productId: string; quantity: number; lineTotal: number }[]
  const row = carried.find((c) => c.productId === product.id)
  expect(row, 'the cancelled session kept its drinks').toBeTruthy()
  expect(row!.quantity, 'the same drinks, same quantity').toBe(2)

  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    const panel = page.getByTestId('pos-carried-drinks')
    await expect(panel, 'the drinks-only page lists them').toBeVisible({ timeout: 15_000 })
    await expect(panel.getByTestId('carried-drink-row')).toHaveCount(1)
    await expect(panel.getByText(name), 'the same drink, by name').toBeVisible()
    // A drink waiting to be charged is not a cart line: the cart is empty until it is added, and the row must not be
    // styled or counted as a line of the invoice (the cart-layout rule counts lines in the cart).
    await expect(page.getByTestId('pos-cart-lines').locator('.pos-line'), 'a waiting drink is not a cart line').toHaveCount(0)
    // Outside test-results on purpose: the suite runs in two passes and Playwright empties test-results at the start of
    // each one, so a screenshot from the first pass never reaches the uploaded artifact.
    await page.screenshot({ path: 'screenshots/zzz-cancelled-session-drinks.png', fullPage: true })

    // Charge them without a session: they go into the cart, and the invoice is the till's own.
    await panel.getByTestId('add-carried-drinks').click()
    await expect(page.getByTestId('pos-cart-lines').getByText(name), 'the drinks are in the cart').toBeVisible()
    await expect(panel.getByText('في الفاتورة')).toBeVisible()
    await page.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
    await expect(page.getByText(/تم البيع/).first()).toBeVisible({ timeout: 20_000 })

    // Charged once, off the list, and stock moved exactly once.
    await expect(panel, 'nothing is left waiting after it is charged').toHaveCount(0)
    const after = await (await request.get(`${API}/api/products?includeIngredients=true`, { headers: S })).json() as { id: string; stockQuantity: number }[]
    expect(after.find((p) => p.id === product.id)?.stockQuantity, 'stock after charging the drinks once').toBe(3)
    const stillCarried = await (await request.get(`${API}/api/sessions/carried`, { headers: S })).json() as unknown[]
    expect(stillCarried.length, 'the charged drinks left the list').toBe(0)
    const movements = await (await request.get(`${API}/api/products/${product.id}/movements`, { headers: S })).json() as { type: string; qtyDelta: number }[]
    expect(movements.filter((m) => m.type === 'Sale').reduce((sum, m) => sum + m.qtyDelta, 0), 'one sale movement of two cans').toBe(-2)
  } finally { await ctx.close() }
})
