import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, settle, staffPage } from './support/helpers'

// Owner, 4 Dec 2026: one shift records one day per person, so a wrong day's answer has no second row to add - the admin
// moves the row itself to the day it belongs to, with a reason, and the move is audited. This is that guard on the actual
// stack (real API, real SQL Server, throwaway CI database): the endpoint itself and the admin's move control, the money
// following the day it moved to without counting twice, and each refusal the guard gives.
const H = { 'X-GHOST-Request': '1' }

const addDays = (day: string, n: number) => {
  const d = new Date(`${day}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + n)
  return d.toISOString().slice(0, 10)
}

test('the move guard on the real stack: a wrong day moves to the right one, the money never counts twice', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)
  const day = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string
  const yesterday = addDays(day, -1)
  const twoBack = addDays(day, -2)
  const stamp = Date.now().toString().slice(-6)

  const makeWorker = async (name: string, from: string) => {
    const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name } })
    expect(made.status(), `create ${name}: ${await made.text()}`).toBeLessThan(300)
    const id = (await made.json()).id as string
    const rate = await request.put(`${API}/api/workers/${id}/day-rate`, { headers: admin, data: { dailyRate: 70, effectiveFrom: from } })
    expect(rate.status(), `day rate for ${name}: ${await rate.text()}`).toBeLessThan(300)
    return id
  }

  const dayCard = async (which: string, headers = admin) =>
    (await (await request.get(`${API}/api/worker-attendance/day?day=${which}`, { headers })).json()) as {
      rows: { workerId: string; status: string; answeredByName: string | null }[]
    }
  const rowOn = async (workerId: string, which: string) => (await dayCard(which)).rows.find((r) => r.workerId === workerId)
  const move = (workerId: string, data: Record<string, unknown>, headers = admin) =>
    request.post(`${API}/api/worker-attendance/${workerId}/move`, { headers, data })
  // Owner (5 Dec 2026): the staff member records, the admin only corrects. So every first answer here comes from staff, and
  // staff can only answer the open day; an earlier day gets its row by moving one.
  const answer = (workerId: string, which: string) =>
    request.post(`${API}/api/worker-attendance/${workerId}`, { headers: staff, data: { status: 'Present', day: which } })

  const name = `نقل يومية ${stamp}`
  // The rate starts a day back so both days have a rate in force: the move must not be refused for a missing rate.
  const workerId = await makeWorker(name, yesterday)
  const reason = `الاسم اتسجل في اليوم الغلط ${stamp}`

  // Staff record حاضر on the wrong day, which is the row that has to move.
  const answered = await answer(workerId, day)
  expect(answered.status(), `record حاضر on the wrong day: ${await answered.text()}`).toBeLessThan(300)
  expect((await rowOn(workerId, day))?.status, 'the wrong day holds the answer').toBe('Present')
  expect((await rowOn(workerId, yesterday))?.status, 'the right day holds nothing yet').toBe('NotAnswered')

  // Staff cannot move anything: the correction is the admin's.
  const staffTried = await move(workerId, { fromDay: day, toDay: yesterday }, staff)
  expect(staffTried.status(), 'a staff token is refused the move').toBe(403)

  // The move itself, on the real endpoint.
  const moved = await move(workerId, { fromDay: day, toDay: yesterday, reason })
  expect(moved.status(), `move the answer: ${await moved.text()}`).toBeLessThan(300)
  expect((await rowOn(workerId, yesterday))?.status, 'the answer is on the day it moved to').toBe('Present')
  expect((await rowOn(workerId, day))?.status, 'and it left the day it was on').toBe('NotAnswered')
  expect((await rowOn(workerId, yesterday))?.answeredByName, 'the move records who made it').toBeTruthy()

  // The audit keeps the move with the reason the admin typed.
  const audited = await (await request.get(`${API}/api/audit-logs?action=Worker.AttendanceMoved&entityId=${workerId}&pageSize=10`, { headers: admin })).json() as { items: { newValues: string | null }[] }
  expect(audited.items.length, 'the move is in the audit').toBeGreaterThan(0)
  // The audit keeps the move as JSON and the server escapes Arabic to \uXXXX, so the fields are read the way the screen
  // reads them rather than matched against the raw text.
  const logged = JSON.parse(audited.items[0].newValues ?? '{}') as { from?: string; to?: string; status?: string; reason?: string }
  expect(logged.from, 'the audit names the day the answer came from').toBe(day)
  expect(logged.to, 'and the day it went to').toBe(yesterday)
  expect(logged.status, 'and what the answer was').toBe('Present')
  expect(logged.reason, 'and the reason the admin typed').toBe(reason)

  // The money follows the day, and a move never counts a day twice: one attended day at 70 across both months.
  const month = (d: string) => d.slice(0, 7)
  const months = Array.from(new Set([month(day), month(yesterday)]))
  const totals = async (worker: string) => {
    let daysPresent = 0
    let earned = 0
    for (const m of months) {
      const list = (await (await request.get(`${API}/api/workers/balances?month=${m}`, { headers: admin })).json()) as { workerId: string; daysPresent: number; earned: number }[]
      const row = list.find((w) => w.workerId === worker)
      daysPresent += row?.daysPresent ?? 0
      earned += row?.earned ?? 0
    }
    return { daysPresent, earned }
  }
  const afterMove = await totals(workerId)
  expect(afterMove.daysPresent, 'one attended day, not two').toBe(1)
  // Attendance is a record and never pays by itself (owner, 12 Dec 2026), so a moved answer moves the record and leaves
  // the money alone: nothing is approved for this month, so the earned figure stays 0 across both months.
  expect(afterMove.earned, 'a moved answer never counts a day twice').toBe(0)

  // Every refusal the guard gives, with its own words.
  const same = await move(workerId, { fromDay: yesterday, toDay: yesterday })
  expect(same.status(), 'the same day is not a move').toBe(400)
  expect((await same.json()).error).toContain('different day')

  const nothingThere = await move(workerId, { fromDay: twoBack, toDay: day })
  expect(nothingThere.status(), 'a day with no answer cannot be moved').toBe(400)
  expect((await nothingThere.json()).error).toContain('No attendance was recorded')

  const future = await move(workerId, { fromDay: yesterday, toDay: addDays(day, 30) })
  expect(future.status(), 'a day that has not happened cannot be answered').toBe(400)
  expect((await future.json()).error).toContain('has not happened yet')

  // A day that already holds an answer for the same person is refused rather than overwritten. This is a second worker so
  // the first one's row is still free for the screen to move below.
  const otherId = await makeWorker(`نقل يومية متعارض ${stamp}`, twoBack)
  expect((await answer(otherId, day)).status()).toBeLessThan(300)
  expect((await move(otherId, { fromDay: day, toDay: yesterday })).status()).toBeLessThan(300)
  expect((await answer(otherId, day)).status(), 'staff record the open day again after the move').toBeLessThan(300)
  const taken = await move(otherId, { fromDay: yesterday, toDay: day })
  expect(taken.status(), 'a day that already holds an answer is refused').toBe(400)
  expect((await taken.json()).error).toContain('already has a day recorded')

  // Owner's review, 4 Dec 2026: after a day is moved away, the shift can still record the day it actually worked.
  const thirdId = await makeWorker(`نقل يومية تالت ${stamp}`, twoBack)
  expect((await answer(thirdId, day)).status()).toBeLessThan(300)
  expect((await move(thirdId, { fromDay: day, toDay: twoBack, reason: `اتنقلت لورا ${stamp}` })).status()).toBeLessThan(300)
  const answeredAgain = await answer(thirdId, day)
  expect(answeredAgain.status(), `the shift records its own day again: ${await answeredAgain.text()}`).toBeLessThan(300)
  expect((await rowOn(thirdId, day))?.status, 'the shift\'s own day now holds the answer').toBe('Present')
  expect((await rowOn(thirdId, twoBack))?.status, 'and the moved day kept its own').toBe('Present')

  // Owner (5 Dec 2026 23:15): the admin may add a day staff never answered, once it has passed; the open day stays staff's.
  const fourthId = await makeWorker(`نقل يومية رابع ${stamp}`, twoBack)
  const openDayTry = await request.post(`${API}/api/worker-attendance/${fourthId}`, { headers: admin, data: { status: 'Present', day } })
  expect(openDayTry.status(), 'the admin cannot record the open day').toBe(400)
  expect((await openDayTry.json()).error).toContain('Only staff record attendance')
  expect((await rowOn(fourthId, day))?.status, 'and nothing was stored for the open day').toBe('NotAnswered')
  const missedDay = await request.post(`${API}/api/worker-attendance/${fourthId}`, { headers: admin, data: { status: 'Present', day: yesterday } })
  expect(missedDay.status(), `the admin adds a passed day nobody answered: ${await missedDay.text()}`).toBeLessThan(300)
  expect((await rowOn(fourthId, yesterday))?.status, 'the missing day now holds the answer').toBe('Present')
  expect((await rowOn(fourthId, yesterday))?.answeredByName, 'recorded by the admin, visibly').toBe('E2E Admin')

  // The admin's own move control on the screen, end to end: the same endpoint through the page.
  const adminCtx = await adminPage(browser)
  try {
    await adminCtx.page.goto('/admin/workers')
    await settle(adminCtx.page)
    const panel = adminCtx.page.getByTestId('admin-attendance-day')
    await expect(panel, 'the admin day view is on the workers page').toBeVisible({ timeout: 20_000 })
    await panel.getByLabel('اليوم', { exact: true }).fill(yesterday)
    const row = panel.locator(`[data-testid="admin-attendance-day-row"][data-worker="${name}"]`)
    await expect(row, 'the moved answer shows on its new day').toBeVisible({ timeout: 20_000 })
    await expect(row.getByTestId('admin-attendance-day-status'), 'and it reads حاضر there').toHaveText('حاضر')
    await adminCtx.page.screenshot({ path: 'test-results/attendance-move-1-day.png', fullPage: true })

    // Move it back through the control: the form takes a day and a reason, then confirms.
    await row.getByTestId('admin-attendance-move').click()
    const form = row.getByTestId('admin-attendance-move-form')
    await expect(form).toBeVisible()
    await form.getByLabel('اليوم اللي هتنقل إليه').fill(day)
    await form.getByLabel('سبب النقل').fill(`رجّعته بالشاشة ${stamp}`)
    await adminCtx.page.screenshot({ path: 'test-results/attendance-move-2-form.png', fullPage: true })
    await form.getByTestId('admin-attendance-move-confirm').click()
    // The admin's day view lists every day-rate worker on the day, answered or not, so the row stays and goes back to
    // "not recorded yet" - the answer left the day, which is what the move means.
    await expect(row.getByTestId('admin-attendance-day-status'), 'the answer leaves the day it moved from').toHaveText('لسه ما اتسجلش', { timeout: 20_000 })
    await expect(panel.getByTestId('admin-attendance-error')).toHaveCount(0)

    await panel.getByLabel('اليوم', { exact: true }).fill(day)
    const back = panel.locator(`[data-testid="admin-attendance-day-row"][data-worker="${name}"]`)
    await expect(back, 'and it is on the day the control moved it to').toBeVisible({ timeout: 20_000 })
    await expect(back.getByTestId('admin-attendance-day-status')).toHaveText('حاضر')
    await adminCtx.page.screenshot({ path: 'test-results/attendance-move-3-moved-back.png', fullPage: true })
  } finally { await adminCtx.ctx.close() }

  // The screen's move and the endpoint's move agree: still one attended day, not two. The record moved and the money
  // did not, because attendance never pays by itself (owner, 12 Dec 2026) and nothing is approved for this month.
  const afterScreen = await totals(workerId)
  expect(afterScreen.daysPresent, 'the day is counted once after the screen moved it').toBe(1)
  expect(afterScreen.earned, 'and the money never moved with it').toBe(0)
})

test('the staff screen has no move control: the correction is the admin\'s', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)
  const day = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string

  // A staff token cannot even ask for a chosen day, which is where the move control lives.
  const staffDay = await request.get(`${API}/api/worker-attendance/day?day=${day}`, { headers: staff })
  expect(staffDay.status(), 'a staff token cannot read a chosen day').toBe(403)

  const staffCtx = await staffPage(browser)
  try {
    await settle(staffCtx.page)
    await expect(staffCtx.page.getByTestId('admin-attendance-day'), 'no admin day view on the staff screen').toHaveCount(0)
    await expect(staffCtx.page.getByTestId('admin-attendance-move'), 'and no move control').toHaveCount(0)
    await staffCtx.page.screenshot({ path: 'test-results/attendance-move-4-staff.png', fullPage: true })
  } finally { await staffCtx.ctx.close() }
})
