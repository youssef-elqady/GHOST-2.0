import { expect, test } from '@playwright/test'
import { API, adminPage, pageReady, pw, staffPage } from '../tests/support/helpers'
import { expectedDrawer, theOneOpenShift } from './support/day'
import { renderLedger } from './support/drawer.mts'
import { record } from './support/numbers'

/**
 * Step 4 of the accepted day: the shift closes blind.
 *
 * The cashier counts the drawer and writes the number without ever being told what the system expected - that is the
 * rule the venue asked for, so the check is that the expected figure is nowhere on the screen before the close. The
 * figure entered is the one this run's own cash movements predict, worked out here from the amounts the suite itself
 * moved - never read off a screen. Then the count is 20 short, and the difference the admin sees has to be exactly -20.
 */
test('the cashier closes the shift without seeing the expected figure, and the admin sees the difference', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  const { shift: before, A: adminHeaders } = await theOneOpenShift(request)
  const asAdmin = await (await request.get(`http://localhost:5153/api/shifts/${before.id}`, { headers: adminHeaders })).json() as { openingCash: number }
  // What the drawer should hold, built from the movements this run made - never from a figure the screen would have
  // had to show the cashier. Then the count is 20 short, so the difference has to come back as exactly -20.
  const { expected, ledger } = expectedDrawer(asAdmin.openingCash)
  // The ledger refuses a movement with no shift, no reference, or the same reference twice, so a scenario that counted
  // anything twice would stop here rather than close against a total nobody produced.
  expect(ledger.steps.length, 'the run must have recorded the drawer movements it made').toBeGreaterThan(0)
  console.log(renderLedger(ledger))
  const counted = Math.round((expected - 20) * 100) / 100
  console.log('counted', counted, 'difference', Math.round((counted - expected) * 100) / 100)

  const { page: sp } = await staffPage(browser)
  await sp.getByRole('button', { name: 'شيفتي' }).first().click()
  await pageReady(sp)

  // Blind: the expected cash is not on the screen before the count is entered. The label the rule names must be absent.
  await expect(sp.getByText('المتوقع', { exact: true }), 'the expected cash must not be on the cashier screen').toHaveCount(0)
  await expect(sp.getByText('الفرق', { exact: true })).toHaveCount(0)
  await sp.screenshot({ path: 'test-results/staging-04-close-blind.png', fullPage: true })

  // The count is the drawer the movements predict, 20 short: the difference must come back as -20, not as a zero that
  // would hide a counting error.
  await sp.getByLabel('النقدية المعدودة (ج.م)').fill(String(counted))

  // A difference with no reason is refused by the server, with its own code - not by a disabled button alone. The
  // cashier's token is used on purpose: this is the rule the cashier meets, not a rule the admin meets.
  const dayId = ((await (await request.get(`${API}/api/business-days/current`, { headers: S })).json()) as { id: string }).id
  const noReason = await request.post(`${API}/api/business-days/${dayId}/shifts/${before.id}/close`, {
    headers: S, data: { actualCash: counted, closingReason: null },
  })
  expect(noReason.status(), `a close with a difference and no reason answered ${noReason.status()}: ${(await noReason.text()).slice(0, 200)}`).toBe(400)
  expect(((await noReason.json()) as { code?: string }).code).toBe('ReasonRequired')
  // And the shift is still open: a refused close changes nothing.
  const stillOpen = (await (await request.get(`${API}/api/shifts/${before.id}`, { headers: A })).json()) as { status: string }
  expect(stillOpen.status).toBe('Open')

  // The screen asks for the reason once the server says the count is short, and the button stays shut until it is given.
  await sp.getByRole('button', { name: 'إغلاق الشيفت' }).click()
  await expect(sp.getByLabel('سبب الفرق')).toBeVisible()
  await expect(sp.getByRole('button', { name: 'إغلاق الشيفت' })).toBeDisabled()
  await sp.getByLabel('سبب الفرق').fill('عجز في الدرج')
  await sp.getByRole('button', { name: 'إغلاق الشيفت' }).click()
  await expect(sp.getByText('تم إغلاق الشيفت')).toBeVisible()
  await sp.screenshot({ path: 'test-results/staging-04-closed.png', fullPage: true })

  const closed = await (await request.get(`${API}/api/shifts/${before.id}`, { headers: A })).json() as
    { status: string; openingCash: number; expectedCash: number; actualCash: number | null; cashDifference: number | null }
  expect(closed.status).toBe('Closed')
  expect(closed.actualCash).toBe(counted)
  // The drawer the server expected is the one this run's movements predict, to the piaster.
  expect(closed.expectedCash).toBe(expected)
  // And the count was 20 short, so the difference is -20 - not a zero that would hide a counting error.
  expect(closed.cashDifference).toBe(-20)
  record('shift.expectedCash.closed', 'api', closed.expectedCash)
  record('shift.actualCash.closed', 'api', closed.actualCash ?? 0)

  const { page: ap } = await adminPage(browser)
  await ap.goto('/admin/shifts')
  await pageReady(ap)
  await expect(ap.getByTestId('cash-difference').first()).toBeVisible()
  // The shift's own page, where the expected, the counted and the difference sit next to the opening cash: the picture
  // the owner asked to see, taken from the stack that just closed the drawer.
  await ap.goto(`/admin/shifts/${before.id}`)
  await pageReady(ap)
  await expect(ap.getByTestId('shift-total-in-note')).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-screen-shift-detail.png', fullPage: true })
  await expect(ap.getByTestId('cash-match').first()).toBeVisible()
  await ap.screenshot({ path: 'test-results/staging-04-admin-sees-difference.png', fullPage: true })
})
