import { expect, type Page, type BrowserContext, type Browser } from '@playwright/test'

export const pw = process.env.E2E_PASSWORD ?? ''
export const API = 'http://localhost:5153'
export const adminRoutes = ['', '/shifts', '/devices', '/users-roles', '/products', '/ingredients', '/inventory', '/sales', '/sessions', '/cash-reconciliation', '/reports', '/settings', '/audit-logs', '/employees', '/analytics']
export const staffNavs = ['الرئيسية', 'الأجهزة والجلسات', 'الطلبات والمنتجات', 'توريد المخزون', 'الفواتير والمدفوعات', 'شيفتي', 'سجل نشاطي']

export async function adminPage(browser: Browser, theme?: 'dark' | 'light'): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext()
  if (theme) await ctx.addInitScript((t) => window.localStorage.setItem('ghost-theme', t), theme)
  const page = await ctx.newPage()
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
  return { ctx, page }
}

export async function staffPage(browser: Browser, theme?: 'dark' | 'light'): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext()
  if (theme) await ctx.addInitScript((t) => window.localStorage.setItem('ghost-theme', t), theme)
  const page = await ctx.newPage()
  await page.goto('/')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.getByText('E2E Staff').first().waitFor()
  return { ctx, page }
}

/**
 * The screen's real amount shape (owner, 4 Dec 2026): a whole amount drops the two zeros ("100 ج.م"), a fraction keeps
 * them ("12.50 ج.م"). Accept both shapes so a display choice never reads as a money bug.
 */
export function amountRe(value: number | string): RegExp {
  const v = Number(value)
  const esc = (s: string) => s.replace(/\./g, '\\.')
  // Anchored to the number itself, not to a substring of a bigger one: the old pattern let 10 match inside "1,100" and
  // 100 match inside "1,100", so zz14 passed on numbers the screen never showed (review P2-6). No digit, comma or dot may
  // touch either end, and the amount may not continue into a decimal part.
  const grouped = String(v).replace(/\B(?=(\d{3})+(?!\d))/g, ',')
  return new RegExp(`(?<![\\d.,])(?:${esc(String(v))}|${esc(v.toFixed(2))}|${esc(grouped)})(?![\\d])(?!\\.\\d)`)
}

/** Visible text of the page, minus script/style, as the user reads it. */
export const visibleText = (page: Page) => page.locator('body').innerText()

/** Latin words that are allowed on screen: the brand, seeded test user names, and technical tokens a user never reads as words. */
export const latinAllow = /\b(GHOST|E2E|Admin|Staff|e2e_admin|e2e_staff|PDF|CSV|Excel|xlsx|PS\d?|PlayStation|PC|EGP|ID|OK|LOUNGE|VIP|Room|SUP|GS)\b/g
export function latinWords(text: string): string[] {
  // Ids are shown as short hex fragments (a-f only): not words. Seeded data and brand names are in the allow list above.
  // Login names typed by the owner (staff_ab12, e2e_admin) are data, not screen copy.
  const cleaned = text.replace(/\b[A-Za-z]+_[A-Za-z0-9_]+\b/g, ' ').replace(latinAllow, ' ')
  return Array.from(new Set((cleaned.match(/[A-Za-z]{2,}/g) ?? []).filter((w) => !/^[a-f]{2,8}$/.test(w))))
}

/** Bounded settle: pages with live polling never reach network idle, so wait at most 4 s, then a short pause. Never hangs. */
export async function settle(page: Page) {
  await page.waitForLoadState('networkidle', { timeout: 4000 }).catch(() => undefined)
  await page.waitForTimeout(300)
}

/**
 * Both shells check the session before they render a page (admin-shell.tsx and staff-gate.tsx show a plain
 * "جارٍ التحقق…" screen while they do, class admin-boot). A spec that reads a page, measures it or screenshots it right
 * after a bare networkidle can land on that placeholder instead of the page: on 6 Dec 2026 operations.spec.ts read
 * /admin/shifts while it was still checking and failed looking for a row that was about to appear. Wait for the shell
 * to finish first, then let the page fetch its data. A page that never showed the placeholder costs nothing.
 */
export async function pageReady(page: Page) {
  await expect(page.locator('.admin-boot'), 'the shell finished checking the session').toHaveCount(0, { timeout: 15_000 })
  await settle(page)
}

/**
 * Opens the caller's shift with exactly the cash the drawer holds (the last closed shift's counted cash, 0 when none has
 * closed). The owner's rule (3 Dec 2026) refuses any other number, so specs must not type their own.
 */
/**
 * A shift cannot be closed while a session is still open or ended but not billed (owner's rule). The shared throwaway
 * database has sessions left by earlier specs, so a spec that closes a shift settles them first: complete, then bill each.
 */
export async function settleOpenSessions(
  request: import('@playwright/test').APIRequestContext,
  adminHeaders: Record<string, string>,
  staffHeaders: Record<string, string>,
  shiftId: string,
) {
  const list = async (status: string) => (await (await request.get(`${API}/api/sessions?status=${status}&shiftId=${shiftId}&pageSize=50`, { headers: adminHeaders })).json() as { items?: { id: string }[] }).items ?? []
  const failures: string[] = []
  for (const s of await list('Active')) {
    const done = await request.post(`${API}/api/sessions/${s.id}/complete`, { headers: staffHeaders, data: { endShiftId: shiftId } })
    if (done.status() >= 300) failures.push(`complete ${s.id}: ${done.status()} ${await done.text()}`)
  }
  // Ended sessions left without an invoice by earlier specs block the close just the same.
  for (const s of await list('Completed')) {
    const billed = await request.post(`${API}/api/sales/checkout`, { headers: staffHeaders, data: { shiftId, items: [], sessionId: s.id, idempotencyKey: `settle-ended-${s.id}` } })
    // A session that already carries an invoice is settled, not a failure. The body is read once: an APIResponse has no
    // clone() (that is the browser's Response), so reading it twice threw and took the whole close down with it.
    if (billed.status() >= 300) {
      const body = await billed.text()
      if (!/already has an invoice/i.test(body)) failures.push(`invoice ${s.id}: ${billed.status()} ${body}`)
    }
  }
  if (failures.length) throw new Error(`settling the shift's sessions failed: ${failures.join(' | ')}`)
}

export async function openShiftWithDrawer(
  request: import('@playwright/test').APIRequestContext,
  headers: Record<string, string>,
  adminHeaders: Record<string, string>,
) {
  if ((await request.get(`${API}/api/shifts/current`, { headers })).status() === 200) return
  const expected = await (await request.get(`${API}/api/shifts/expected-opening`, { headers })).json() as { amount: number | null }
  // Null means a shift is open somewhere, so there is no opening to suggest. Sending 0 then hides the reason behind the
  // open rule's refusal ("The drawer holds 40.00 now"), which is how C18 spent a run looking like a product bug.
  if (expected.amount === null) {
    const stillOpen = await request.get(`${API}/api/shifts/current`, { headers })
    throw new Error(`the opening suggestion is null while /api/shifts/current answers ${stillOpen.status()}: ${(await stillOpen.text()).slice(0, 200)}`)
  }
  const day = await (await request.get(`${API}/api/business-days/current`, { headers })).json()
  const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: adminHeaders })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
  const opened = await request.post(`${API}/api/business-days/${day.id}/shifts`, { data: { staffUserId: me.id, openingCash: expected.amount }, headers })
  if (opened.status() >= 300) throw new Error(`opening the shift failed: ${opened.status()} ${await opened.text()}`)
}

/**
 * CI-only clock control (the API maps /api/test/clock only when GHOST_TEST_CLOCK=1, the database is named GHOST_E2E_<digits>
 * and SQL Server is on the runner loopback). The attendance card's hour is the venue's hour, so a spec that needs the
 * evening moves the server clock to a chosen hour of the shift's day instead of waiting for it.
 */
export async function setVenueHour(
  request: import('@playwright/test').APIRequestContext,
  adminHeaders: Record<string, string>,
  day: string,
  hour: number,
  minute = 0,
) {
  const target = cairoInstant(day, hour, minute)
  const set = await request.post(`${API}/api/test/clock`, { headers: adminHeaders, data: { utcNow: target.toISOString() } })
  if (set.status() >= 300) throw new Error(`the test clock is not available on this stack: ${set.status()} ${await set.text()}`)
  return target
}

/** Puts the server back on the real clock. Always call it in a finally: the clock is one per process and the suite shares it. */
export async function realClock(request: import('@playwright/test').APIRequestContext, adminHeaders: Record<string, string>) {
  const set = await request.post(`${API}/api/test/clock`, { headers: adminHeaders, data: { utcNow: new Date().toISOString() } })
  if (set.status() >= 300) throw new Error(`resetting the test clock failed: ${set.status()} ${await set.text()}`)
}

/** The UTC instant of a venue wall-clock time, read through the zone's own offset so a DST day cannot shift the hour. */
function cairoInstant(day: string, hour: number, minute: number): Date {
  const pad = (n: number) => String(n).padStart(2, '0')
  const naive = Date.parse(`${day}T${pad(hour)}:${pad(minute)}:00Z`)
  const offsetMinutes = (t: number) => {
    const name = new Intl.DateTimeFormat('en-US', { timeZone: 'Africa/Cairo', timeZoneName: 'longOffset' })
      .formatToParts(new Date(t)).find((p) => p.type === 'timeZoneName')?.value ?? 'GMT+00:00'
    const m = /GMT([+-])(\d{2}):(\d{2})/.exec(name)
    return m ? (m[1] === '-' ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3])) : 0
  }
  let instant = naive - offsetMinutes(naive) * 60_000
  instant = naive - offsetMinutes(instant) * 60_000
  return new Date(instant)
}
