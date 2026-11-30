import { expect, test } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// New spec (addition). Real API, throwaway DB (CI only). A paused session must read "متوقفة مؤقتًا" on the staff device card,
// not "قيد التشغيل". The session is cancelled inside the free window at the end, so it leaves no sale or invoice behind.
const H = { 'X-GHOST-Request': '1' }

test('staff device card shows a paused session as paused', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const tok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })).json()).accessToken as string
  const S = { Authorization: `Bearer ${tok}`, ...H }
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json()
  const devices = await (await request.get(`${API}/api/devices`, { headers: S })).json() as { id: string; name: string; status: string; rates: { playType: string }[] }[]
  const device = devices.find((d) => d.status === 'Available' && d.rates.length > 0)
  expect(device, 'a free device with a rate is needed').toBeTruthy()
  const started = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: device!.id, playType: device!.rates[0].playType } })
  expect(started.status(), 'start session').toBeLessThan(300)
  const sessionId = (await started.json()).sessionId as string
  const { ctx, page } = await staffPage(browser)
  try {
    await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
    await settle(page)
    const card = page.locator('button.device-card', { hasText: device!.name }).first()
    await expect(card).toContainText('قيد التشغيل')
    const paused = await request.post(`${API}/api/sessions/${sessionId}/pause`, { headers: S })
    expect(paused.status(), 'pause session').toBeLessThan(300)
    await page.reload()
    await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
    await settle(page)
    const card2 = page.locator('button.device-card', { hasText: device!.name }).first()
    await expect(card2, 'paused is shown as paused').toContainText('متوقفة مؤقتًا')
    await page.screenshot({ path: 'test-results/zz9x-device-paused.png', fullPage: true })
  } finally {
    await request.post(`${API}/api/sessions/${sessionId}/cancel`, { headers: S, data: { endShiftId: shift.id, reason: 1, details: 'اختبار' } })
    await ctx.close()
  }
})
