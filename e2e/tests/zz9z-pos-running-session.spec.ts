import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// New spec (addition). Real API, throwaway DB (CI only). A product can be added to a RUNNING session from the POS.
// The backend only invoices a completed session, so the POS must not offer payment while the session runs.
const H = { 'X-GHOST-Request': '1' }

test('POS adds products to a running session, then bills it after it ends', async ({ browser, request }) => {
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

  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    const select = page.getByLabel(/ربط بجلسة منتهية/)
    await expect(select.locator(`option[value="run:${sessionId}"]`), 'the running session is offered').toHaveCount(1)
    await select.selectOption(`run:${sessionId}`)
    await expect(page.getByTestId('running-session-note')).toBeVisible()
    await expect(page.getByRole('button', { name: 'تأكيد البيع نقدًا' }), 'no payment while the session runs').toHaveCount(0)
    await page.locator('[data-testid^="pos-tile-"]:not([disabled])').first().click() // the POS opens on category tiles
    await page.locator('button.pos-card:not([disabled])').first().click()
    await expect(page.getByTestId('running-item-row')).toHaveCount(1, { timeout: 15_000 })
    const items = await (await request.get(`${API}/api/sessions/${sessionId}/items`, { headers: S })).json() as unknown[]
    expect(items.length, 'the item is stored on the running session').toBe(1)
    await page.screenshot({ path: 'test-results/zz9z-pos-running-session.png', fullPage: true })

    // End the session, then bill it: the stored item joins the invoice.
    const done = await request.post(`${API}/api/sessions/${sessionId}/complete`, { headers: S, data: { endShiftId: shift.id } })
    expect(done.status(), 'complete session').toBeLessThan(300)
    await page.reload()
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    await page.getByLabel(/ربط بجلسة منتهية/).selectOption(sessionId)
    await expect(page.getByText(/أضيف أثناء الجلسة/)).toBeVisible()
    await page.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
    await expect(page.getByText(/تم البيع/).first()).toBeVisible()
  } finally { await ctx.close() }
})
