import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, settle } from './support/helpers'

// Owner, 12 Dec 2026: there is no day rate for an employee at all. A monthly salary the admin sets is enough, and the
// day-rate field is only a calculator: "if the day is 200 it tells him the month is 6000". So this spec no longer asserts
// a day-rate payroll row. It asserts the calculator on the card - 200 x 30 - that pressing "استخدم الرقم" only fills the
// approved amount field, and that saving it is what moves the month's money.

const H = { 'X-GHOST-Request': '1' }

test('the day rate is a calculator: 200 a day suggests 6,000 and writes nothing until the admin saves it', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)

  const stamp = Date.now().toString().slice(-6)
  const name = `حاسبة ${stamp}`
  const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name } })
  expect(made.status(), `create the worker: ${await made.text()}`).toBeLessThan(300)
  const workerId = (await made.json()).id as string

  const businessDate = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string
  const month = businessDate.slice(0, 7)

  const ctx = await adminPage(browser)
  try {
    await ctx.page.goto('/admin/workers')
    await settle(ctx.page)

    const card = ctx.page.getByTestId('worker-card').filter({ hasText: name })
    await expect(card, 'the person has a card').toBeVisible({ timeout: 20_000 })
    await card.getByRole('button').first().click()

    // The calculator: 200 a day is a 6,000 month, and it multiplies by 30 - never by the days that happened to be worked.
    const calculator = card.getByTestId('worker-calculator')
    await expect(calculator, 'the calculator is on the card').toBeVisible()
    await calculator.getByRole('textbox').fill('200')
    await expect(card.getByTestId('worker-calculator-suggestion')).toContainText('6,000')

    // Nothing is written by the suggestion alone: the ledger still has no approved amount for this month.
    const before = await (await request.get(`${API}/api/salaries?month=${month}`, { headers: admin })).json() as { items: { workerId: string | null; monthlyAmount: number }[] }
    expect(before.items.find((row) => row.workerId === workerId)?.monthlyAmount ?? 0, 'the suggestion wrote nothing').toBe(0)

    // "استخدم الرقم" fills the figure that pays for this person. This worker has no staff account, so the approved
    // amount is the monthly salary on his card (owner, 12 Dec 2026: the read order falls back to the card wage), and that
    // is the field the button fills. Nothing is written until the admin saves it.
    await calculator.getByRole('button', { name: 'استخدم الرقم' }).click()
    const wageEditor = card.getByTestId('worker-wage-editor')
    await expect(wageEditor.getByRole('textbox'), 'the suggestion lands in the field that exists for him').toHaveValue('6000')
    await wageEditor.getByRole('button', { name: 'حفظ المرتب' }).click()

    await expect
      .poll(async () => {
        const after = await (await request.get(`${API}/api/salaries?month=${month}`, { headers: admin })).json() as { items: { workerId: string | null; monthlyAmount: number }[] }
        return after.items.find((row) => row.workerId === workerId)?.monthlyAmount ?? 0
      }, { timeout: 20_000 })
      .toBe(6000)

    await ctx.page.screenshot({ path: 'screenshots/salaries-1-day-rate-calculator.png', fullPage: true })
  } finally {
    await ctx.ctx.close()
  }
})
