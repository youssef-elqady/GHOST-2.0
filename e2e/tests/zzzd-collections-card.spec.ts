import { expect, test, type Page } from '@playwright/test'
import { API, adminPage, openShiftWithDrawer, pageReady, pw, settleOpenSessions } from './support/helpers'

// D2 (6 Dec 2026): the collections card summed every counted shift in the range, so every shift that opened with the
// previous close counted the carried cash again, once per shift. The owner's rule is one drawer, one figure: what the
// drawer holds is the newest count less what was taken out of it after that close, and nothing else.
//
// This spec proves the number on the owner's screen, not the API behind it. It builds a known drawer (a closed shift
// counted at opening + 400, then an owner collection of 250 after the close), then requires the card on
// /admin/collections to equal the treasury pool at the same moment, and not the sum of every count in the range.
// Tagged @closes-shift because it closes a shift, so it runs in the serial pass and never beside another closer.
const H = { 'X-GHOST-Request': '1' }

/** Reads a rendered money figure: Latin or Arabic-Indic digits, thousands separators and a currency suffix. */
function cardMoney(text: string): number {
  const arabic = '٠١٢٣٤٥٦٧٨٩'
  const latin = text.replace(/[٠-٩]/g, (d) => String(arabic.indexOf(d))).replace(/٫/g, '.').replace(/٬/g, ',')
  const found = latin.match(/-?\d[\d,]*(?:\.\d+)?/)
  return found ? Number(found[0].replace(/,/g, '')) : Number.NaN
}

test('@closes-shift the collections drawer card shows the one drawer, not the sum of every count in the range', async ({ browser, request }) => {
  test.setTimeout(300_000)
  // An APIResponse body is read once (no clone()): read the text, then parse it, never both.
  const login = async (username: string) => {
    const res = await request.post(`${API}/api/auth/login`, { data: { username, password: pw }, headers: H })
    const body = await res.text()
    expect(res.status(), `signing in as ${username}: ${body}`).toBeLessThan(300)
    return { Authorization: `Bearer ${JSON.parse(body).accessToken}`, ...H }
  }
  const admin = await login('e2e_admin')
  const staff = await login('e2e_staff')

  // A known drawer to read: close whatever is open, then open and close one shift this spec owns.
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  if (cur.status() !== 200) {
    await openShiftWithDrawer(request, staff, admin)
    cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  }
  expect(cur.status(), 'a shift is open to work from').toBe(200)
  const open = await cur.json()
  await settleOpenSessions(request, admin, staff, open.id)
  const closed = await request.post(`${API}/api/business-days/${open.businessDayId}/shifts/${open.id}/close`, {
    headers: staff,
    data: { actualCash: open.openingCash, closingReason: 'فرق في الدرج — إعداد فحص كارت التحصيل', deficitAsStaffDebt: false },
  })
  expect(closed.status(), `the shift in the way closes: ${await closed.text()}`).toBeLessThan(300)

  // The shift under test: opens on the drawer, closes counted 400 over it, so the drawer holds a real number.
  const expectedOpening = await (await request.get(`${API}/api/shifts/expected-opening`, { headers: staff })).json() as { amount: number | null }
  const opening = Number(expectedOpening.amount ?? 0)
  const day = await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()
  const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: admin })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
  const opened = await request.post(`${API}/api/business-days/${day.id}/shifts`, { headers: staff, data: { staffUserId: me.id, openingCash: opening } })
  const openedBody = await opened.text()
  expect(opened.status(), `the shift under test opens on the drawer: ${openedBody}`).toBeLessThan(300)
  // The open endpoint answers { shiftId }, not { id }: reading the wrong field sent "undefined" into the close path and
  // the API answered 403, which looked like a permission problem. Fail here, at the shape, if it ever changes again.
  const mine = JSON.parse(openedBody) as { shiftId?: string }
  expect(mine.shiftId, `the open response carries the new shift's id: ${openedBody}`).toMatch(/^[0-9a-f-]{36}$/i)
  const mineShiftId = mine.shiftId as string
  const counted = opening + 400
  const closedMine = await request.post(`${API}/api/business-days/${day.id}/shifts/${mineShiftId}/close`, {
    headers: staff,
    data: { actualCash: counted, closingReason: '', deficitAsStaffDebt: false },
  })
  expect(closedMine.status(), `the shift under test closes counted ${counted}: ${await closedMine.text()}`).toBeLessThan(300)

  // The owner takes 250 out of the drawer after the close: this is the part the card used to add back.
  const collected = 250
  const collect = await request.post(`${API}/api/treasury/collect`, {
    headers: admin,
    data: { amount: collected, reason: 'تحصيل المالك — فحص كارت التحصيل', idempotencyKey: `collections-card-${mineShiftId}` },
  })
  expect(collect.status(), `the owner collects ${collected}: ${await collect.text()}`).toBeLessThan(300)

  // What the API says the drawer holds, and what the report says the newest count less the post-close draw is.
  const pool = await (await request.get(`${API}/api/treasury/pool`, { headers: admin })).json() as { poolTotal?: number; expectedCash?: number; amount?: number }
  const poolTotal = Number(pool.poolTotal ?? pool.expectedCash ?? pool.amount)
  const from = new Date(Date.now() - 180 * 86_400_000).toISOString()
  const to = new Date().toISOString()
  const report = await (await request.get(`${API}/api/reports/shifts?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`, { headers: admin })).json() as { shiftId: string; actualCash: number; openedAt: string; drawnAfterClose?: number }[]
  const newest = [...report].filter((r) => r.shiftId !== mineShiftId).sort((a, b) => Date.parse(b.openedAt) - Date.parse(a.openedAt))[0]
  const mineRow = report.find((r) => r.shiftId === mineShiftId)
  expect(mineRow, 'the shift under test is in the report').toBeTruthy()
  expect(Number(mineRow!.drawnAfterClose ?? 0), 'the report carries what was taken out after this close').toBe(collected)
  expect(poolTotal, 'the pool is the newest count less the post-close collection').toBe(counted - collected)
  expect(newest, 'an earlier close exists in the range, so a sum could be wrong').toBeTruthy()
  const sumOfCounts = report.reduce((sum, r) => sum + Number(r.actualCash ?? 0), 0)
  expect(sumOfCounts, 'the sum of every count is a different number, so the two cannot be confused').not.toBe(poolTotal)

  // The screen: the card the owner reads must show that same figure.
  const { ctx, page } = await adminPage(browser) as { ctx: { close: () => Promise<void> }; page: Page }
  try {
    await page.goto('/admin/collections')
    await pageReady(page)
    const card = page.getByTestId('collections-in-drawer')
    await expect(card, 'the drawer card is on the screen').toBeVisible({ timeout: 20_000 })
    await expect(card).toContainText('اللي في الدرج فعلاً')
    const shown = cardMoney(await card.locator('strong').innerText())
    await page.screenshot({ path: 'e2e/screenshots/collections-drawer-card.png', fullPage: true })
    expect(shown, `the card reads the pool (${poolTotal}), not the sum of every count (${sumOfCounts})`).toBe(poolTotal)
  } finally { await ctx.close() }
})
