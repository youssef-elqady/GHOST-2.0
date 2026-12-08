import { expect, test } from '@playwright/test'
import { API, amountRe, openShiftWithDrawer, pw, staffPage } from './support/helpers'

// The worker-withdrawals screen had no spec that read it: it was walked by the QA inventory and exercised through the API
// by zz9, which is not the same thing as the screen working. This spec uses the screen and checks the two halves of the
// claim: the entry the person sees, and the drawer the entry comes out of.
// Real API, throwaway DB (CI only). Nothing here closes the shift.
const H = { 'X-GHOST-Request': '1' }

test('worker withdrawals screen: a withdrawal is recorded, shown, and takes the drawer down by its amount', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }

  // A withdrawal comes out of the staff member's own open drawer, so the shift has to exist before the screen is used.
  await openShiftWithDrawer(request, S, A)
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json()
  const expected = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: A })).json()).expectedCash as number

  // The admin adds the person; the screen must then offer that person by name. The name carries a stamp so this run's
  // row can never be confused with a row an earlier run left behind.
  const stamp = Date.now().toString().slice(-6)
  const workerName = `عامل سحب ${stamp}`
  const created = await request.post(`${API}/api/workers`, { headers: A, data: { name: workerName } })
  expect(created.status(), 'the admin adds the person the withdrawal is for').toBeLessThan(300)

  const { ctx, page } = await staffPage(browser)
  await page.getByTestId('nav-worker-withdrawals').click()
  await expect(page.getByTestId('withdrawals-section')).toBeVisible()

  // An empty form cannot be submitted: no person, no amount, no drawer entry.
  await expect(page.getByTestId('withdrawals-submit'), 'an empty form is refused before it is sent').toBeDisabled()

  // The person the admin just created is in the picker.
  const person = page.getByTestId('withdrawals-person')
  await expect(person.locator('option', { hasText: workerName }), 'the new person is offered by name').toHaveCount(1)

  const before = await expected()
  const amount = 75
  const note = `سحب تجريبي ${stamp}`
  await person.selectOption({ label: workerName })
  await page.getByTestId('withdrawals-amount').fill(String(amount))
  await page.getByTestId('withdrawals-note').fill(note)
  await expect(page.getByTestId('withdrawals-submit'), 'a filled form can be submitted').toBeEnabled()
  await page.getByTestId('withdrawals-submit').click()

  // What the person sees: their own entry, with the right amount and the note they typed.
  const row = page.getByTestId('withdrawals-row').filter({ hasText: workerName }).first()
  await expect(row, 'the entry appears in the shift list').toBeVisible()
  await expect(row.getByTestId('withdrawals-row-amount')).toHaveText(amountRe(amount))
  await expect(row).toContainText(note)

  // What the venue sees: the drawer the money came out of is down by exactly that amount.
  expect(await expected(), 'expected cash falls by the amount withdrawn').toBeCloseTo(before - amount, 2)

  // What the till must not see: the person's balance, their wage, or a per-person total. Those are the admin's figures.
  const section = await page.getByTestId('withdrawals-section').innerText()
  expect(section, 'the staff screen carries no balance or wage').not.toMatch(/رصيد|المرتب|الأجر|أجر/)
  await expect(page.getByTestId('withdrawals-section').locator('[data-testid="worker-balance"]'), 'no balance is rendered here').toHaveCount(0)

  await ctx.close()
})
