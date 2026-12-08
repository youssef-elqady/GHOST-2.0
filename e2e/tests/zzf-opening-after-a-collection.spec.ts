import { expect, test } from '@playwright/test'
import { API, openShiftWithDrawer, pw, settle, settleOpenSessions, staffPage } from './support/helpers'

// Owner, 8 Dec 2026, from the C18 probe: the opening screen offered a figure the open rule then refused, because the
// suggestion came from the treasury pool and the rule validated the drawer itself. Now both read one figure. This spec
// proves it in the browser: the owner collects part of the counted cash, the screen shows what is left, and the server
// accepts exactly that number when the cashier presses the button.
const H = { 'X-GHOST-Request': '1' }

test('@closes-shift the opening screen shows the amount the server accepts after the owner collects', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const admin = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: H })).json()).accessToken}`, ...H }
  const staff = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })).json()).accessToken}`, ...H }

  // A known drawer: close whatever is open at a counted 400, so the next opening is measured against a real count.
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  if (cur.status() !== 200) {
    await openShiftWithDrawer(request, staff, admin)
    cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  }
  expect(cur.status(), 'a shift is open, so there is a close to measure the next opening against').toBe(200)
  const open = await cur.json()
  await settleOpenSessions(request, admin, staff, open.id)
  const closed = await request.post(`${API}/api/business-days/${open.businessDayId}/shifts/${open.id}/close`, {
    headers: staff, data: { actualCash: 400, closingReason: 'فرق في الدرج — إعداد الاختبار', deficitAsStaffDebt: false },
  })
  expect(closed.status(), `the shift closes with the counted 400: ${await closed.text()}`).toBeLessThan(300)

  // The owner takes 150 out of that drawer afterwards: 250 is left, and 250 is what the next shift must open with.
  const collected = 150
  const collect = await request.post(`${API}/api/treasury/collect`, {
    headers: admin, data: { amount: collected, reason: 'تحصيل المالك — فحص شاشة الافتتاح', idempotencyKey: `opening-prefill-${open.id}` },
  })
  expect(collect.status(), `the owner collects ${collected}: ${await collect.text()}`).toBeLessThan(300)
  const expected = await (await request.get(`${API}/api/shifts/expected-opening`, { headers: staff })).json() as { amount: number | null }
  expect(expected.amount, 'the suggestion is the counted 400 less what the owner took, never the pool answer of 0').toBe(400 - collected)

  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByText('شيفتي').first().click()
    await expect(page.getByTestId('opening-drawer')).toContainText(`افتح شيفتك بـ ${400 - collected}`)
    await expect(page.getByRole('button', { name: 'فتح الشيفت' })).toBeEnabled()

    // The number on screen is the number the server accepts: pressing the button opens the shift, which the rule refuses
    // for any other amount.
    await page.getByRole('button', { name: 'فتح الشيفت' }).click()
    await expect.poll(async () => (await request.get(`${API}/api/shifts/current`, { headers: staff })).status(), { timeout: 15_000 })
      .toBe(200)
    await expect(page.getByTestId('opening-drawer')).toHaveCount(0)
    await settle(page)
  } finally { await ctx.close() }
})
