import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, realClock, settle, setVenueHour, staffPage } from './support/helpers'

// Owner, 4 Dec 2026: a whole amount shows without the two zeros (100 ج.م) and a fraction keeps two decimals (12.50 ج.م).
// Calculation stays at two decimals everywhere; this is display only, and admin and staff come through one shared
// formatter so they cannot drift apart. One value on two surfaces: a worker's day rate is money the Admin sets, the
// staff attendance card shows and the admin worker page repeats. Real API, throwaway DB (CI only).
const H = { 'X-GHOST-Request': '1' }

test('a whole amount drops the two zeros and a fraction keeps two decimals on the admin and the staff screen', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)
  const day = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string

  const stamp = Date.now().toString().slice(-6)
  const wholeName = `يومية صحيحة ${stamp}`
  const fractionName = `يومية كسر ${stamp}`
  const makeWorker = async (name: string, dailyRate: number) => {
    const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name } })
    expect(made.status(), `create ${name}: ${await made.text()}`).toBeLessThan(300)
    const id = (await made.json()).id as string
    const rate = await request.put(`${API}/api/workers/${id}/day-rate`, { headers: admin, data: { dailyRate, effectiveFrom: day } })
    expect(rate.status(), `day rate ${dailyRate} for ${name}: ${await rate.text()}`).toBeLessThan(300)
  }
  await makeWorker(wholeName, 70)
  await makeWorker(fractionName, 12.5)

  // The staff screen: the pinned attendance card names each rate in the app's shape. The card appears at eight in the
  // evening (owner, 4 Dec 2026), so the CI test clock puts the venue at 20:30 for this check and the clock goes back after.
  await setVenueHour(request, admin, day, 20, 30)
  const staffCtx = await staffPage(browser)
  try {
    const card = staffCtx.page.getByTestId('attendance-card')
    await expect(card, 'the card is pinned while a shift is open').toBeVisible({ timeout: 20_000 })
    const wholeRow = card.locator(`[data-testid="attendance-row"][data-worker="${wholeName}"]`)
    const fractionRow = card.locator(`[data-testid="attendance-row"][data-worker="${fractionName}"]`)
    // Owner (20 Dec 2026): the card asks who came and carries no wage. The rate is a pay figure and pay is the Admin's,
    // so the two money shapes below are checked on the admin screen, where the same two numbers are shown.
    await expect(wholeRow, 'the person is on the card').toBeVisible()
    await expect(fractionRow, 'and so is the other one').toBeVisible()
    await expect(wholeRow.getByTestId('attendance-rate'), 'no rate on the staff card').toHaveCount(0)
    await expect(fractionRow.getByTestId('attendance-rate'), 'no rate on the staff card').toHaveCount(0)
    await staffCtx.page.screenshot({ path: 'test-results/money-shape-staff.png', fullPage: true })
  } finally { await realClock(request, admin); await staffCtx.ctx.close() }

  // The admin screen: the same two numbers, same shape, from the same formatter.
  const adminCtx = await adminPage(browser)
  try {
    await adminCtx.page.goto('/admin/workers')
    await settle(adminCtx.page)
    const wholeCard = adminCtx.page.getByTestId('worker-card').filter({ hasText: wholeName })
    await expect(wholeCard, 'the worker is on the admin page').toBeVisible({ timeout: 20_000 })
    await wholeCard.locator('.worker-head').click()
    // The rate sits in the calculator now (owner, 12 Dec 2026: the day rate is a calculator, not a payroll row), and the
    // suggestion line repeats it through the same formatter: "الشهر = 70 ج.م × 30 = 2,100 ج.م".
    await expect(wholeCard.getByTestId('worker-calculator-suggestion'), 'a whole rate on the admin screen drops the two zeros').toContainText('70 ج.م')
    const fractionCard = adminCtx.page.getByTestId('worker-card').filter({ hasText: fractionName })
    await expect(fractionCard, 'the fractional worker is on the admin page').toBeVisible()
    await fractionCard.locator('.worker-head').click()
    await expect(fractionCard.getByTestId('worker-calculator-suggestion'), 'a fractional rate on the admin screen keeps two decimals').toContainText('12.50 ج.م')
    await adminCtx.page.screenshot({ path: 'test-results/money-shape-admin.png', fullPage: true })
  } finally { await adminCtx.ctx.close() }
})
