import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, settle } from './support/helpers'

// Owner, 11 Dec 2026: the worker card has to say what is left of the salary, and say it in both directions - "له" when the
// month still owes him money and "عليه ... (سلفة)" when he has taken more than he earned. The two runs before this one
// photographed the card with the row hidden behind a success toast, and with a day-rate person whose row does not compute
// at all, so this spec seeds both directions from one run and dismisses the notices before the shutter.

const H = { 'X-GHOST-Request': '1' }

test('the card shows what is left of the salary, owed and overdrawn, with nothing covering it', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)

  const businessDate = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string
  const month = businessDate.slice(0, 7)
  const stamp = Date.now().toString().slice(-6)

  // The row only renders for a person tied to a staff account: admin-workers.tsx builds it as
  // `!daily && w.linkedUserId ? salaryOf(w.linkedUserId) : null`, so a person created by name alone can never show it.
  // Each person here gets their own fresh staff account, made through the same endpoint the admin screen uses, so the
  // spec does not take the account the consistency spec later links for its own salary check.
  const makeStaffUser = async (userName: string) => {
    const made = await request.post(`${API}/api/users/staff`, {
      headers: admin,
      data: { userName, fullName: `حساب ${userName}`, initialPassword: pw }
    })
    expect(made.status(), `create the staff account ${userName}: ${await made.text()}`).toBeLessThan(300)
    return (await made.json()).id as string
  }

  const makeWorker = async (name: string, monthlySalary: number, linkedUserId: string) => {
    const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name, linkedUserId } })
    expect(made.status(), `create ${name}: ${await made.text()}`).toBeLessThan(300)
    const id = (await made.json()).id as string
    const wage = await request.put(`${API}/api/workers/${id}/wage`, { headers: admin, data: { monthlySalary, effectiveFrom: `${month}-01` } })
    expect(wage.status(), `set the wage of ${name}: ${await wage.text()}`).toBeLessThan(300)
    return id
  }

  // Direction one: a full salary with nothing taken, so the month still owes him all of it. 900 keeps the figure under a
  // thousand, so the assertion does not depend on how the screen groups digits.
  const owedName = `مرتب كامل ${stamp}`
  await makeWorker(owedName, 900, await makeStaffUser(`e2e_sal_owed_${stamp}`))

  // Direction two: what he took is bigger than what he earned, so the card must read "عليه ... (سلفة)". The advance comes
  // out of the open drawer, and the product only lets the person whose shift is open record it: "a withdrawal comes out of
  // your drawer and needs exactly one open shift of yours". Admin is refused here, and that refusal is the product being
  // right, not the spec. The amount is read from the drawer rather than assumed, so the spec does not depend on what the
  // earlier specs left in it, and the salary is set from the advance so the shortfall is exactly 300.
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: staff })).json() as { id: string }
  const drawer = await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: admin })).json() as { expectedCash: number }
  // A hundred stays in the drawer: the specs that run after this one record small expenses and withdrawals of their own
  // (seven for the staff expense, eleven and thirteen for the withdrawals screen), and an advance that emptied the drawer
  // is what turned the staff-expense spec red on ee7e701.
  const advanceAmount = Math.min(Math.floor(drawer.expectedCash) - 100, 900)
  expect(advanceAmount, 'the drawer needs at least 2 in it to record an advance, and this spec cannot fund it').toBeGreaterThan(1)
  const overSalary = advanceAmount > 301 ? advanceAmount - 300 : 1
  const shortfall = overSalary - advanceAmount

  const overName = `سلفة ${stamp}`
  const overId = await makeWorker(overName, overSalary, await makeStaffUser(`e2e_sal_over_${stamp}`))
  const advance = await request.post(`${API}/api/worker-withdrawals`, {
    headers: staff,
    data: { workerId: overId, amount: advanceAmount, note: 'سلفة', idempotencyKey: `advance-${stamp}` }
  })
  expect(advance.status(), `record the advance: ${await advance.text()}`).toBeLessThan(300)

  // The ledger the card reads, checked before the screen so a wrong figure is not blamed on the rendering.
  const salaries = await (await request.get(`${API}/api/salaries?month=${month}`, { headers: admin })).json() as {
    items: { workerId: string | null; name: string; monthlyAmount: number; due: number; paid: number; advances: number; remaining: number }[]
  }
  const owedRow = salaries.items.find((row) => row.workerId && row.name === owedName)
  const overRow = salaries.items.find((row) => row.workerId && row.name === overName)
  expect(owedRow, 'the salaried person has a row').toBeTruthy()
  expect(overRow, 'the person with the advance has a row').toBeTruthy()
  expect(owedRow!.monthlyAmount - owedRow!.paid - owedRow!.advances, 'what is left for the salaried person').toBe(900)
  expect(overRow!.monthlyAmount - overRow!.paid - overRow!.advances, 'what the person with the advance owes').toBe(shortfall)
  expect(shortfall, 'the second direction is a shortfall, not a surplus').toBeLessThan(0)

  const ctx = await adminPage(browser)
  try {
    await ctx.page.goto('/admin/workers')
    await settle(ctx.page)

    // Both cards, opened: the row lives inside the expanded card.
    for (const name of [owedName, overName]) {
      const card = ctx.page.getByTestId('worker-card').filter({ hasText: name })
      await expect(card, `${name} has a card`).toBeVisible({ timeout: 20_000 })
      await card.getByRole('button').first().click()
      await expect(card.getByTestId('worker-salary-left'), `${name} shows what is left of the salary`).toBeVisible({ timeout: 10_000 })
    }

    const owedCard = ctx.page.getByTestId('worker-card').filter({ hasText: owedName })
    const overCard = ctx.page.getByTestId('worker-card').filter({ hasText: overName })
    await expect(owedCard.getByTestId('worker-salary-left')).toContainText('له')
    await expect(owedCard.getByTestId('worker-salary-left')).toContainText('900')
    await expect(overCard.getByTestId('worker-salary-left')).toContainText('عليه')
    await expect(overCard.getByTestId('worker-salary-left')).toContainText(String(Math.abs(shortfall)))
    await expect(overCard.getByTestId('worker-salary-left')).toContainText('سلفة')

    // The notices that covered the row in the earlier photographs. Each one closes on its own button, and the region is
    // empty before the shutter, so what the image shows is the card and nothing on top of it.
    const toasts = ctx.page.getByTestId('toast')
    for (let i = 0; i < 10 && (await toasts.count()) > 0; i++) {
      await toasts.first().getByRole('button').click().catch(() => undefined)
    }
    await expect(toasts, 'nothing is covering the card when the picture is taken').toHaveCount(0, { timeout: 15_000 })

    await ctx.page.screenshot({ path: 'screenshots/payroll-left-of-salary-both-directions.png', fullPage: true })
  } finally {
    await ctx.ctx.close()
  }
})
