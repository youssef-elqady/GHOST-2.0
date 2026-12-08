import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, settle } from './support/helpers'

// Owner, 8 Dec 2026 (option A on 0013): a person paid by the day reads the same figure on the two places the workers page
// shows money - his own card, and المستحق عن العمل at the top, which sums the salaries rows. Before this the salaries side
// had no day-rate path at all, so that top figure read 0 due for every day-rate person while his card read what his days
// were worth. This is the screen half of the fix; the SQL Server test carries the arithmetic.

const H = { 'X-GHOST-Request': '1' }

test('a day-rate person lands in المستحق عن العمل with the figure on his own card', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)

  const stamp = Date.now().toString().slice(-6)
  const name = `يومية ${stamp}`
  const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name } })
  expect(made.status(), `create the worker: ${await made.text()}`).toBeLessThan(300)
  const workerId = (await made.json()).id as string

  const businessDate = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string
  const month = businessDate.slice(0, 7)
  // The rate starts on the first of the month, so every day of it this run answers counts at 200.
  const rate = await request.put(`${API}/api/workers/${workerId}/day-rate`, { headers: admin, data: { dailyRate: 200, effectiveFrom: `${month}-01` } })
  expect(rate.status(), `set the day rate: ${await rate.text()}`).toBeLessThan(300)

  // The days before today, added by the admin: staff never answered them, and a day that has not happened cannot be
  // answered at all. Three back, or as many as the month has.
  const today = new Date(`${businessDate}T00:00:00Z`)
  const pastDays: string[] = []
  for (let back = 1; back <= 3; back++) {
    const day = new Date(today)
    day.setUTCDate(day.getUTCDate() - back)
    if (day.toISOString().slice(0, 7) !== month) break
    pastDays.push(day.toISOString().slice(0, 10))
  }
  expect(pastDays.length, 'the run needs at least one day of the month that has passed').toBeGreaterThan(0)
  for (const day of pastDays) {
    const answered = await request.post(`${API}/api/worker-attendance/${workerId}`, { headers: admin, data: { status: 'Present', day } })
    expect(answered.status(), `record ${day}: ${await answered.text()}`).toBeLessThan(300)
  }
  const expected = pastDays.length * 200

  // The ledger both screens read: his row is due what his days are worth, and the month's total includes it.
  const salaries = await (await request.get(`${API}/api/salaries?month=${month}`, { headers: admin })).json() as {
    items: { workerId: string | null; name: string; monthlyAmount: number; due: number; advances: number; remaining: number }[]
    totalDue: number
  }
  const mine = salaries.items.find((row) => row.workerId === workerId)
  expect(mine, 'the day-rate person has a row on the salaries side').toBeTruthy()
  expect(mine!.due, `${pastDays.length} days at 200`).toBe(expected)
  expect(mine!.remaining).toBe(expected)

  const ctx = await adminPage(browser)
  try {
    // The salaries total and the worker cards live on the workers screen; /admin/employees renders a different view.
    await ctx.page.goto('/admin/workers')
    await settle(ctx.page)

    // The figure at the top of the page, read off the screen and compared with the ledger it comes from.
    const dueTotal = ctx.page.getByTestId('salary-due-total')
    await expect(dueTotal, 'المستحق عن العمل is on the page').toBeVisible({ timeout: 20_000 })
    const shown = Number((await dueTotal.innerText()).replace(/[^\d.]/g, ''))
    expect(shown, 'the top figure is the salaries total, not a short one').toBe(Math.round(salaries.totalDue * 100) / 100)

    // His own card: the same number, on the same screen.
    const card = ctx.page.getByTestId('worker-card').filter({ hasText: name })
    await expect(card, 'the person has a card').toBeVisible({ timeout: 20_000 })
    await card.getByRole('button').first().click()
    await expect(card.getByTestId('worker-earned')).toContainText(String(expected))
    await ctx.page.screenshot({ path: 'test-results/salaries-1-day-rate-on-both-sides.png', fullPage: true })
  } finally {
    await ctx.ctx.close()
  }
})
