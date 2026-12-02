import { expect, test } from '@playwright/test'

// Movie sessions on real API + SQL (throwaway DB, CI only): a session switches from play to movie on the same device,
// each segment is billed at its own rate, the admin sees the movie part, staff do not, and a device with no movie rate refuses it.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms))

test('movie: switch play to movie, each part at its own rate, admin-only movie amount', async ({ request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    const day = await (await request.get(`${API}/api/business-days/current`, { headers: S })).json()
    const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
    expect((await request.post(`${API}/api/business-days/${day.id}/shifts`, { data: { staffUserId: me.id, openingCash: 500 }, headers: S })).status()).toBeLessThan(300)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await cur.json()

  // A room with play 3600/h (1 EGP per second) and movie 7200/h (2 EGP per second)
  const stamp = Date.now()
  const mk = async (name: string, rates: { playType: string; hourlyRate: number }[]) => {
    const r = await request.post(`${API}/api/devices`, { headers: A, data: { name, category: 'غرفة', rates } })
    expect(r.status(), 'create device ' + name).toBeLessThan(300)
    const id = ((await r.json()) as { deviceId: string }).deviceId
    await request.post(`${API}/api/devices/${id}/activate`, { headers: A })
    return { id }
  }
  const room = await mk(`فيلم ${stamp}`, [{ playType: 'Single', hourlyRate: 3600 }, { playType: 'Movie', hourlyRate: 7200 }])
  const plain = await mk(`عادي ${stamp}`, [{ playType: 'Single', hourlyRate: 3600 }])

  // A device with no movie rate refuses movie, at start and by switching
  const refusedStart = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: plain.id, playType: 'Movie' } })
  expect(refusedStart.status()).toBe(400)
  const p = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: plain.id, playType: 'Single' } })
  expect(p.status()).toBeLessThan(300)
  const plainSession = (await p.json()).sessionId as string
  expect((await request.post(`${API}/api/sessions/${plainSession}/play-type`, { headers: S, data: { playType: 'Movie' } })).status()).toBe(400)
  // Cancel it (free window): a completed-but-uninvoiced session would block closing the shared shift in later specs.
  expect((await request.post(`${API}/api/sessions/${plainSession}/cancel`, { headers: S, data: { endShiftId: shift.id, reason: 1, details: 'اختبار رفض الفيلم' } })).status()).toBeLessThan(300)

  // Play for a few seconds, switch to movie, a few more, finish, bill
  const s = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: room.id, playType: 'Single' } })
  expect(s.status(), 'start').toBeLessThan(300)
  const sessionId = (await s.json()).sessionId as string
  await sleep(3000)
  const sw = await request.post(`${API}/api/sessions/${sessionId}/play-type`, { headers: S, data: { playType: 'Movie' } })
  expect(sw.status(), 'switch to movie').toBeLessThan(300)
  await sleep(4000)
  expect((await request.post(`${API}/api/sessions/${sessionId}/complete`, { headers: S, data: { endShiftId: shift.id } })).status()).toBeLessThan(300)
  const sold = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, sessionId, items: [], amountReceived: 100000, idempotencyKey: 'movie-' + stamp } })
  expect(sold.status(), 'checkout').toBe(201)
  const sale = await sold.json()

  // Two segments, Single then Movie, at their own rates
  const printed = await (await request.post(`${API}/api/sales/${sale.id}/print`, { headers: A })).json()
  const types = printed.gaming.segments.map((g: { playType: string }) => g.playType)
  const rates = printed.gaming.segments.map((g: { hourlyRate: number }) => g.hourlyRate)
  expect(types).toEqual(['Single', 'Movie'])
  expect(rates).toEqual([3600, 7200])

  // Admin sees the movie part, it is part of the total, and more than a play-only second at 1 EGP would give
  const mv = await request.get(`${API}/api/sales/${sale.id}/movie-amount`, { headers: A })
  expect(mv.status()).toBe(200)
  const movieAmount = (await mv.json()).amount as number
  expect(movieAmount).toBeGreaterThanOrEqual(6)
  expect(movieAmount).toBeLessThanOrEqual(sale.total)
  expect(sale.total).toBeGreaterThanOrEqual(movieAmount + 2)

  // Staff never see it
  expect((await request.get(`${API}/api/sales/${sale.id}/movie-amount`, { headers: S })).status()).toBe(403)
})
