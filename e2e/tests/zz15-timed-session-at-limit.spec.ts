import { openShiftWithDrawer } from './support/helpers'
import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// NEW spec (v2). Real API, throwaway DB (CI only). Proves the timed-session at-limit flow end to end:
// T-5 warning visible, at-limit panel with the 3 choices, extend adds time, open-ended clears the limit,
// end bills normally. Waits real time at the 5-minute minimum limit twice.
const H = { 'X-GHOST-Request': '1' }

test('timed session: T-5 warning, at-limit choices, extend, open-ended, then billed', async ({ browser, request }) => {
  test.setTimeout(15 * 60_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    const day = await (await request.get(`${API}/api/business-days/current`, { headers: S })).json()
    const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
    await openShiftWithDrawer(request, S, A)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await cur.json()

  const devices = await (await request.get(`${API}/api/devices`, { headers: S })).json() as { id: string; name: string; status: string; rates: { playType: string }[] }[]
  const device = devices.find((d) => d.status === 'Available' && d.rates.length > 0)
  expect(device, 'a free device with a rate is needed').toBeTruthy()
  const started = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: device!.id, playType: device!.rates[0].playType, timeLimitMinutes: 5 } })
  expect(started.status(), 'start timed session').toBeLessThan(300)
  const sessionId = (await started.json()).sessionId as string
  const limitOf = async () => (await (await request.get(`${API}/api/sessions/${sessionId}`, { headers: S })).json()).timeLimitMinutes as number | null

  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
    await settle(page)
    // This spec's own device, not the first running card: other specs run in parallel against the same database, so
    // "the first running device" can be somebody else's session, and extending that one leaves this session at 5.
    await page.locator('button.device-card', { hasText: device!.name }).first().click({ timeout: 20_000 })
    const dialog = page.getByRole('dialog')

    // T-5 warning: a 5-minute limit is inside the warning band from the start.
    await expect(dialog.getByText(/اسأل اللاعب/), 'T-5 warning asks the player').toBeVisible()
    await page.screenshot({ path: 'test-results/zz15-t5-warning.png', fullPage: true })

    // At the limit: the 3-choice panel appears (real wait to the 5-minute limit).
    await expect(dialog.getByText('خلص وقت الجلسة'), 'at-limit panel').toBeVisible({ timeout: 360_000 })
    await expect(dialog.getByTestId('make-open-ended')).toBeVisible()
    await expect(dialog.getByTestId('extend-time')).toBeVisible()
    await page.screenshot({ path: 'test-results/zz15-at-limit-panel.png', fullPage: true })

    // (b) extend: +5 minutes on top of the elapsed 5, the panel clears and the limit grows.
    await dialog.getByLabel('زود وقت (دقائق)').fill('5')
    await dialog.getByTestId('extend-time').click()
    await expect.poll(limitOf, { timeout: 15_000 }).toBe(10)
    await expect(dialog.getByText('خلص وقت الجلسة')).toHaveCount(0)
    await page.screenshot({ path: 'test-results/zz15-extended.png', fullPage: true })

    // The limit comes around again; this time switch to open-ended.
    await expect(dialog.getByText('خلص وقت الجلسة'), 'at-limit panel again').toBeVisible({ timeout: 360_000 })
    await dialog.getByTestId('make-open-ended').click()
    await expect.poll(limitOf, { timeout: 15_000 }).toBe(null)
    await expect(dialog.getByText('خلص وقت الجلسة')).toHaveCount(0)
    await expect(dialog.getByText(/اسأل اللاعب/)).toHaveCount(0)
    await page.screenshot({ path: 'test-results/zz15-open-ended.png', fullPage: true })

    // (a) end the session from the dialog; it bills like any other session.
    await dialog.getByRole('button', { name: 'إنهاء الجلسة' }).click()
    await page.getByRole('button', { name: 'نعم، أنهِ الجلسة' }).click()
    await expect(page.getByText('انتهت الجلسة')).toBeVisible()
    await page.getByRole('button', { name: 'لاحقًا' }).click()

    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    await page.getByLabel(/ربط بجلسة منتهية/).selectOption(sessionId)
    await page.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
    await expect(page.getByText(/تم البيع/).first()).toBeVisible()
    await page.screenshot({ path: 'test-results/zz15-billed.png', fullPage: true })
  } finally { await ctx.close() }
})
