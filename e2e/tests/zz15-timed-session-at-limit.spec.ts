import { openShiftWithDrawer } from './support/helpers'
import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// Real API, throwaway DB (CI only). The owner's rule for timed sessions (his words, 5 Dec 2026 16:52 and 16:55,
// confirmed back to him 15:07): five minutes before the limit a warning appears with two options, «هيخلص ويقوم» and
// «هيكمل»; «هيكمل» opens extra time (+30 min) or open-ended; if nobody chooses, the session closes by itself exactly at
// the time. So extend and open-ended are exercised INSIDE the warning band, and the no-choice path asserts the session
// is closed after the limit and that nothing offers more time. (Earlier this spec clicked extend after the limit and
// raced the auto-close sweep: that was testing behaviour the owner forbade.)
const H = { 'X-GHOST-Request': '1' }

test('timed session: the warning offers +30 and open-ended before the limit; with no choice it closes by itself at the limit', async ({ browser, request }) => {
  test.setTimeout(15 * 60_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    await openShiftWithDrawer(request, S, A)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await cur.json()

  const devices = await (await request.get(`${API}/api/devices`, { headers: S })).json() as { id: string; name: string; status: string; rates: { playType: string }[] }[]
  const device = devices.find((d) => d.status === 'Available' && d.rates.length > 0)
  expect(device, 'a free device with a rate is needed').toBeTruthy()
  const start = async () => {
    const r = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: device!.id, playType: device!.rates[0].playType, timeLimitMinutes: 5 } })
    expect(r.status(), 'start timed session').toBeLessThan(300)
    return (await r.json()).sessionId as string
  }
  const detail = async (id: string) => (await (await request.get(`${API}/api/sessions/${id}`, { headers: S })).json()) as { status: string; timeLimitMinutes: number | null }
  const limitOf = (id: string) => async () => (await detail(id)).timeLimitMinutes
  const statusOf = (id: string) => async () => (await detail(id)).status
  const finish = async (id: string) => expect((await request.post(`${API}/api/sessions/${id}/complete`, { headers: S, data: { endShiftId: shift.id } })).status()).toBeLessThan(300)

  let { ctx, page } = await staffPage(browser)
  const openDialog = async () => {
    // The device list refreshes every 45s, so a session started now needs a fresh load to show as running.
    await ctx.close()
    ;({ ctx, page } = await staffPage(browser))
    await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
    await settle(page)
    // This spec's own device, not the first running card: other specs share the database.
    await page.locator('button.device-card', { hasText: device!.name }).first().click({ timeout: 20_000 })
    return page.getByRole('dialog')
  }
  try {
    // 1) Inside the warning band (a 5-minute limit is in it from the start): «هيكمل» then +30 moves the end time.
    const one = await start()
    let dialog = await openDialog()
    await expect(dialog.getByTestId(`session-warning-${one}`), 'the warning shows with two options').toBeVisible()
    await expect(dialog.getByTestId(`warning-finish-${one}`)).toBeVisible()
    await dialog.getByTestId(`warning-continue-${one}`).click()
    await page.screenshot({ path: 'test-results/zz15-t5-warning.png', fullPage: true })
    await dialog.getByTestId(`warning-plus-30-${one}`).click()
    await expect.poll(limitOf(one), { timeout: 15_000 }).toBe(35)
    await expect(dialog.getByTestId(`session-warning-${one}`), 'the warning is gone once the end time moved').toHaveCount(0)
    await finish(one)
    await page.keyboard.press('Escape')

    // 2) Inside the band again, on a new session: «هيكمل» then open-ended clears the limit.
    const two = await start()
    dialog = await openDialog()
    await dialog.getByTestId(`warning-continue-${two}`).click()
    await dialog.getByTestId(`warning-open-${two}`).click()
    await expect.poll(limitOf(two), { timeout: 15_000 }).toBe(null)
    await expect(dialog.getByTestId(`session-warning-${two}`)).toHaveCount(0)
    await page.screenshot({ path: 'test-results/zz15-open-ended.png', fullPage: true })
    await finish(two)
    await page.keyboard.press('Escape')

    // 3) No choice: «هيخلص ويقوم» changes nothing on the server, and the session closes by itself at the limit.
    const three = await start()
    dialog = await openDialog()
    await dialog.getByTestId(`warning-finish-${three}`).click()
    expect((await detail(three)).timeLimitMinutes, '«هيخلص ويقوم» does not touch the limit').toBe(5)
    // Real wait to the 5-minute limit; the server sweep closes it within its 15 second period.
    await expect.poll(statusOf(three), { timeout: 420_000, intervals: [5_000] }).toBe('Completed')
    // The screen shows the closed state, and never offers more time after the limit.
    await expect(dialog.getByText('انتهت الجلسة'), 'the dialog shows the closed state').toBeVisible({ timeout: 30_000 })
    await expect(dialog.getByTestId('extend-time')).toHaveCount(0)
    await expect(dialog.getByTestId('make-open-ended')).toHaveCount(0)
    await expect(dialog.getByTestId(`session-warning-${three}`)).toHaveCount(0)
    await page.screenshot({ path: 'test-results/zz15-closed-at-limit.png', fullPage: true })
    // The closed session bills like any other.
    await page.getByRole('button', { name: 'لاحقًا' }).click()
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    await page.getByLabel(/ربط بجلسة منتهية/).selectOption(three)
    await page.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
    await expect(page.getByText(/تم البيع/).first()).toBeVisible()
    await page.screenshot({ path: 'test-results/zz15-billed.png', fullPage: true })
  } finally { await ctx.close() }
})
