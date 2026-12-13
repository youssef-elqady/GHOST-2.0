import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, realClock, settle, setVenueHour, staffPage } from './support/helpers'

// Owner, 4 Dec 2026: Mahmoud Sabry is on a fixed 70 EGP day. Every day a shift is open the screen asks whether he came.
// حاضر is recorded for that day and مجاش is recorded as an absence. Attendance is a record (owner, 12 Dec 2026: one
// payroll path, the approved monthly amount pays), so neither answer moves money by itself - the day it recorded is what
// the admin's day count and the approved amount read. A person who has answered leaves the card at once (owner, 4 Dec 2026), so the card only ever holds the
// people still to answer, and a day with nobody left unanswered shows no card at all. Who answered is read on the admin's
// own day view.
const H = { 'X-GHOST-Request': '1' }

test('a day rate: حاضر counts the day at 70, مجاش is recorded and takes nothing', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)

  const stamp = Date.now().toString().slice(-6)
  const name = `محمود صبري ${stamp}`
  const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name } })
  expect(made.status(), `create the worker: ${await made.text()}`).toBeLessThan(300)
  const workerId = (await made.json()).id as string
  const day = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string
  const rate = await request.put(`${API}/api/workers/${workerId}/day-rate`, { headers: admin, data: { dailyRate: 70, effectiveFrom: day } })
  expect(rate.status(), `set the day rate: ${await rate.text()}`).toBeLessThan(300)
  // Owner (5 Dec 2026): the admin never records حاضر or مجاش. A first answer from an admin token is refused, and nothing is stored.
  const adminFirst = await request.post(`${API}/api/worker-attendance/${workerId}`, { headers: admin, data: { status: 'Present' } })
  expect(adminFirst.status(), 'the admin cannot record a first answer').toBe(400)
  expect((await adminFirst.json()).error).toContain('Only staff record attendance')

  // The staff screen: the card is there for him, unanswered, and it names his rate. It appears at eight in the evening
  // (owner, 4 Dec 2026), so the CI test clock puts the venue at 20:30 for this check and the clock goes back after.
  await setVenueHour(request, admin, day, 20, 30)
  const staffCtx = await staffPage(browser)
  try {
    const card = staffCtx.page.getByTestId('attendance-card')
    await expect(card, 'the card is pinned while a shift is open').toBeVisible({ timeout: 20_000 })
    const row = card.locator(`[data-testid="attendance-row"][data-worker="${name}"]`)
    await expect(row).toBeVisible()
    await expect(row).toContainText('70')
    await expect(row.getByTestId('attendance-present')).toBeVisible()
    await staffCtx.page.screenshot({ path: 'test-results/attendance-1-unanswered.png', fullPage: true })

    // The till screen belongs to the pay button: no attendance card over it (admin call, 4 Dec 2026), and the card is
    // back the moment he returns to his home screen.
    await staffCtx.page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(staffCtx.page)
    await expect(staffCtx.page.getByTestId('attendance-card'), 'no attendance card over the till').toHaveCount(0, { timeout: 10_000 })
    await staffCtx.page.getByRole('button', { name: /الرئيسية/ }).first().click()
    await settle(staffCtx.page)
    await expect(staffCtx.page.getByTestId('attendance-card'), 'the card is back on his home screen').toBeVisible({ timeout: 15_000 })

    // حاضر: the day counts for him at 70, and his row leaves the card at once.
    await row.getByTestId('attendance-present').click()
    await expect(row, 'an answered person is not on the card any more').toHaveCount(0, { timeout: 15_000 })
    await staffCtx.page.screenshot({ path: 'test-results/attendance-2-present.png', fullPage: true })

    const month = day.slice(0, 7)
    const balanceOf = async () => (await (await request.get(`${API}/api/workers/balances?month=${month}`, { headers: admin })).json() as { workerId: string; dayRate: number | null; daysPresent: number; earned: number; balance: number }[]).find((w) => w.workerId === workerId)!
    const afterPresent = await balanceOf()
    expect(afterPresent.dayRate, 'the rate is on his balance row').toBe(70)
    expect(afterPresent.daysPresent, 'one attended day').toBe(1)
    // The attendance card records the day; it does not pay it. Nothing is approved for the month, so nothing is earned.
    expect(afterPresent.earned, 'attendance is a record and pays nothing by itself').toBe(0)

    // مجاش: recorded, adds nothing, and takes nothing away. The staff card no longer offers a change once the row is gone,
    // so the admin corrects the answer staff recorded - which is the only way a wrong tap can be fixed (the admin never records a first answer).
    const corrected = await request.post(`${API}/api/worker-attendance/${workerId}`, { headers: admin, data: { status: 'Absent', day } })
    expect(corrected.status(), `the admin corrects to مجاش: ${await corrected.text()}`).toBeLessThan(300)
    await staffCtx.page.reload()
    await settle(staffCtx.page)
    await expect(staffCtx.page.locator(`[data-testid="attendance-row"][data-worker="${name}"]`), 'still not on the card after the correction').toHaveCount(0, { timeout: 15_000 })
    const afterAbsent = await balanceOf()
    expect(afterAbsent.earned, 'an absence adds nothing').toBe(0)
    expect(afterAbsent.balance, 'and never deducts').toBe(0)
    expect(afterAbsent.daysPresent, 'the absent day does not count as attended').toBe(0)
    await staffCtx.page.screenshot({ path: 'test-results/attendance-3-absent.png', fullPage: true })
  } finally { await realClock(request, admin); await staffCtx.ctx.close() }

  // The admin sees the same person with his rate and his attended days.
  const adminCtx = await adminPage(browser)
  try {
    await adminCtx.page.goto('/admin/workers')
    await settle(adminCtx.page)
    const workerCard = adminCtx.page.getByTestId('worker-card').filter({ hasText: name })
    await expect(workerCard, 'the worker is on the admin page').toBeVisible({ timeout: 20_000 })
    await workerCard.locator('.worker-head').click()
    await expect(workerCard.getByTestId('worker-calculator-suggestion')).toContainText('70 ج.م')
    // The card's days figure carries its own testid since the 5 Dec 2026 rework (أيام العمل, with hours beside it).
    await expect(workerCard.getByTestId('worker-days')).toHaveText('0')
    await adminCtx.page.screenshot({ path: 'test-results/attendance-4-admin.png', fullPage: true })
  } finally { await adminCtx.ctx.close() }
})
