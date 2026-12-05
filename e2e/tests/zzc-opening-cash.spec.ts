import { expect, test, type Page } from '@playwright/test'
import { API, openShiftWithDrawer, pw, settleOpenSessions, staffPage, settle } from './support/helpers'

// Owner's rule (3 Dec 2026): a shift opens with the cash the previous shift closed with. Less than that, the drawer does
// not have it; more than that, the person is opening with money that is not in the drawer. Real API, throwaway DB (CI only).
const H = { 'X-GHOST-Request': '1' }

test('@closes-shift the shift screen refuses an opening that does not match what the drawer holds', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const admin = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: H })).json()).accessToken}`, ...H }
  const staff = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })).json()).accessToken}`, ...H }

  // Make sure the venue's drawer number is known: close whatever is open with a counted 500, so the next opening must be 500.
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  // Nothing open? Open one with the shared helper, so there is a close for the next opening to be measured against.
  if (cur.status() !== 200) {
    await openShiftWithDrawer(request, staff, admin)
    cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  }
  if (cur.status() === 200) {
    const open = await cur.json()
    // A close is refused while a session is open or ended but unbilled, so settle whatever earlier specs left behind.
    await settleOpenSessions(request, admin, staff, open.id)
    // A close below the required cash is refused without a reason (his rule), and the shared throwaway DB carries earlier
    // sales, so the counted 500 is short. The reason is recorded with the close; the next opening is measured against 500.
    const closed = await request.post(`${API}/api/business-days/${open.businessDayId}/shifts/${open.id}/close`, { headers: staff, data: { actualCash: 500, closingReason: 'فرق في الدرج — إعداد الاختبار', deficitAsStaffDebt: false } })
    expect(closed.status(), `the shift closes with the counted 500: ${await closed.text()}`).toBeLessThan(300)
  }
  const expected = await (await request.get(`${API}/api/shifts/expected-opening`, { headers: staff })).json()
  // Null means a shift is still open, so the next opening has nothing to be measured against: say which one.
  const stillOpen = await (await request.get(`${API}/api/shifts/current`, { headers: staff })).json().catch(() => null)
  expect(expected.amount, `the drawer holds the previous closing cash (open shift now: ${JSON.stringify(stillOpen)})`).toBe(500)

  // The API refuses both wrong numbers, and the message carries the real drawer number.
  const day = await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()
  const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: admin })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
  const low = await request.post(`${API}/api/business-days/${day.id}/shifts`, { headers: staff, data: { staffUserId: me.id, openingCash: 400 } })
  expect(low.status(), 'less than the drawer is refused').toBe(400)
  expect((await low.json()).error).toContain('The drawer holds 500.00')
  const high = await request.post(`${API}/api/business-days/${day.id}/shifts`, { headers: staff, data: { staffUserId: me.id, openingCash: 600 } })
  expect(high.status(), 'more than the drawer is refused').toBe(400)
  expect((await high.json()).error).toContain('The drawer holds less than that')

  // The screen takes no amount at all: it states the drawer balance and one button opens the shift on it (owner, 19:13).
  const { ctx, page } = await staffPage(browser) as { ctx: { close: () => Promise<void> }; page: Page }
  try {
    await page.getByText('شيفتي').first().click()
    await expect(page.getByRole('heading', { name: /الشيفت الحالي/ })).toBeVisible()
    // Blind close (owner, 5 Dec 2026): the line states the amount the shift opens with, never the expected drawer figure.
    await expect(page.getByTestId('opening-drawer')).toContainText('افتح شيفتك بـ 500')
    await expect(page.getByTestId('opening-drawer')).not.toContainText('الدرج فيه')
    await expect(page.getByLabel(/رصيد الافتتاح/)).toHaveCount(0)
    await expect(page.locator('input[inputmode="decimal"]')).toHaveCount(0)
    await expect(page.getByTestId('opening-cash-mismatch')).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'فتح الشيفت' })).toBeEnabled()
    await page.screenshot({ path: 'test-results/zzc-opening-drawer.png', fullPage: true })
    await settle(page)
  } finally { await ctx.close() }
})
