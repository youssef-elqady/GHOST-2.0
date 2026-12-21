import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, realClock, settle, setVenueHour, staffPage } from './support/helpers'

// Owner, 4 Dec 2026: the attendance card appears from eight in the evening while a shift is open, and it stays until the
// person answers. The hour is the venue's, not the device's, so this walks a real server through 19:59, 20:00 and 23:00
// with the CI test clock (throwaway database only) and reads the card the staff screen actually shows at each of them.
const H = { 'X-GHOST-Request': '1' }

test('the card is not up at 19:59, is up at 20:00, and is still waiting at 23:00', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)
  const day = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string

  const stamp = Date.now().toString().slice(-6)
  const name = `بطاقة الساعة ${stamp}`
  const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name } })
  expect(made.status(), `create the worker: ${await made.text()}`).toBeLessThan(300)
  const workerId = (await made.json()).id as string
  const rate = await request.put(`${API}/api/workers/${workerId}/day-rate`, { headers: admin, data: { dailyRate: 70, effectiveFrom: day } })
  expect(rate.status(), `set the day rate: ${await rate.text()}`).toBeLessThan(300)

  const staffCard = async () => (await (await request.get(`${API}/api/worker-attendance/day`, { headers: staff })).json()) as {
    day: string
    shiftOpen: boolean
    available: boolean
    rows: { workerId: string; status: string }[]
  }

  const staffCtx = await staffPage(browser)
  try {
    // 19:59 - a shift is open and this person has not answered, and the card is still not up.
    await setVenueHour(request, admin, day, 19, 59)
    const before = await staffCard()
    expect(before.shiftOpen, 'a shift is open at 19:59').toBe(true)
    expect(before.rows.some((r) => r.workerId === workerId), 'and this person is waiting to be asked').toBe(true)
    expect(before.available, 'but the card is not up yet at 19:59').toBe(false)
    await staffCtx.page.reload()
    await settle(staffCtx.page)
    await expect(staffCtx.page.getByTestId('attendance-card'), 'no card on the screen at 19:59').toHaveCount(0)
    await staffCtx.page.screenshot({ path: 'test-results/attendance-gate-1-1959.png', fullPage: true })

    // 20:00 - the same shift, the same unanswered person, and now the card is there.
    await setVenueHour(request, admin, day, 20, 0)
    const atEight = await staffCard()
    expect(atEight.available, 'the card is up at 20:00').toBe(true)
    expect(atEight.day, 'and it belongs to the shift\'s day').toBe(day)
    await staffCtx.page.reload()
    await settle(staffCtx.page)
    const card = staffCtx.page.getByTestId('attendance-card')
    await expect(card, 'the card is on the screen at 20:00').toBeVisible({ timeout: 20_000 })
    const row = card.locator(`[data-testid="attendance-row"][data-worker="${name}"]`)
    await expect(row, 'with the person still to answer').toBeVisible()
    await expect(row.getByTestId('attendance-rate'), 'and no wage on it').toHaveCount(0)
    await staffCtx.page.screenshot({ path: 'test-results/attendance-gate-2-2000.png', fullPage: true })

    // 23:00 - it never disappears at a cut-off: it is still waiting to be answered.
    await setVenueHour(request, admin, day, 23, 0)
    const late = await staffCard()
    expect(late.available, 'the card is still up at 23:00').toBe(true)
    await staffCtx.page.reload()
    await settle(staffCtx.page)
    await expect(row, 'and the person is still being asked at 23:00').toBeVisible({ timeout: 20_000 })
    await staffCtx.page.screenshot({ path: 'test-results/attendance-gate-3-2300.png', fullPage: true })

    // Past midnight the same shift is still open and still waiting: the card must stay up, not fall off at 00:00.
    const nextDay = new Date(`${day}T00:00:00Z`)
    nextDay.setUTCDate(nextDay.getUTCDate() + 1)
    await setVenueHour(request, admin, nextDay.toISOString().slice(0, 10), 0, 30)
    const afterMidnight = await staffCard()
    expect(afterMidnight.day, 'the card is still the shift\'s own day after midnight').toBe(day)
    expect(afterMidnight.available, 'and it is still up at 00:30 while the shift is open').toBe(true)
    await staffCtx.page.reload()
    await settle(staffCtx.page)
    await expect(row, 'the person is still being asked after midnight').toBeVisible({ timeout: 20_000 })
    await staffCtx.page.screenshot({ path: 'test-results/attendance-gate-4-0030.png', fullPage: true })

    // Answering records on the shift's day, which is the only day the hour must never move.
    await row.getByTestId('attendance-present').click()
    await expect(row, 'the answered person leaves the card').toHaveCount(0, { timeout: 20_000 })
    const recorded = await (await request.get(`${API}/api/worker-attendance/day?day=${day}`, { headers: admin })).json() as { rows: { workerId: string; status: string }[] }
    expect(recorded.rows.find((r) => r.workerId === workerId)?.status, 'the answer landed on the shift\'s day').toBe('Present')
  } finally {
    await realClock(request, admin)
    await staffCtx.ctx.close()
  }
})
