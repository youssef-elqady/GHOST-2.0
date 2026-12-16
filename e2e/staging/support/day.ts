import { appendFileSync } from 'node:fs'
import { expect, type APIRequestContext, type Page } from '@playwright/test'
import { window } from './numbers'
import { venueToday } from './venue-window.mts'
import { drawerLedger, readMovements, type Ledger } from './drawer.mts'

export const API = process.env.E2E_API_URL ?? 'http://localhost:5153'
export const pw = process.env.E2E_PASSWORD ?? ''

export async function token(request: APIRequestContext, user: string): Promise<string> {
  const r = await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })
  expect(r.status(), `login as ${user} answered ${r.status()}`).toBe(200)
  return (await r.json()).accessToken as string
}

/**
 * The day is opened once, in the setup project, and every step of the acceptance run works on it. A step that opened
 * its own day and its own shift would leave the venue with several shifts open at once - a state the venue never has -
 * and the numbers each step checked would belong to different drawers.
 */
export async function openTheDay(request: APIRequestContext) {
  const A = { Authorization: `Bearer ${await token(request, 'e2e_admin')}` }
  const S = { Authorization: `Bearer ${await token(request, 'e2e_staff')}` }

  const day = await request.post(`${API}/api/business-days`, {
    // The venue's date, not UTC's: at 00:30 in Cairo a business day opened on the UTC date is the day before.
    data: { businessDate: venueToday() }, headers: A,
  })
  // 409 means it is already open, which is the state this setup wants.
  expect([200, 201, 409], `opening the business day answered ${day.status()}: ${(await day.text()).slice(0, 200)}`).toContain(day.status())

  const open = await openShifts(request, A)
  if (open.length === 0) {
    const expected = await (await request.get(`${API}/api/shifts/expected-opening`, { headers: S })).json() as { amount: number | null }
    expect(expected.amount, 'the opening suggestion must not be null when no shift is open').not.toBeNull()
    const current = await (await request.get(`${API}/api/business-days/current`, { headers: S })).json() as { id: string }
    const me = ((await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items as { id: string; userName: string }[])
      .find((u) => u.userName === 'e2e_staff')!.id
    const opened = await request.post(`${API}/api/business-days/${current.id}/shifts`, {
      data: { staffUserId: me, openingCash: expected.amount }, headers: S,
    })
    expect(opened.status(), `opening the shift answered ${opened.status()}: ${(await opened.text()).slice(0, 200)}`).toBeLessThan(300)
  }

  const after = await openShifts(request, A)
  expect(after.length, `the day must start with exactly one open shift, found ${after.length}`).toBe(1)
}

async function openShifts(request: APIRequestContext, A: Record<string, string>) {
  const page = await request.get(`${API}/api/shifts?status=Open&pageSize=50`, { headers: A })
  expect(page.status(), `listing open shifts answered ${page.status()}`).toBe(200)
  return (await page.json()).items as { id: string; openingCash: number }[]
}

/**
 * Every step reads the one open shift instead of creating its own, and fails when the venue is in a state it can never
 * be in - no open shift, or two.
 */
export type OpenShift = {
  id: string
  status: string
  /** Null for a staff read: the cashier never receives a money figure. */
  openingCash: number | null
  expectedCash: number | null
  actualCash: number | null
  cashDifference: number | null
}

export async function theOneOpenShift(request: APIRequestContext) {
  const A = { Authorization: `Bearer ${await token(request, 'e2e_admin')}` }
  const S = { Authorization: `Bearer ${await token(request, 'e2e_staff')}` }
  const open = await openShifts(request, A)
  expect(open.length, `expected exactly one open shift, found ${open.length}`).toBe(1)
  const current = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json() as OpenShift
  expect(current.id, 'the open shift and the cashier\'s own shift must be the same one').toBe(open[0].id)
  return { shift: current, A, S }
}

/**
 * Every movement the acceptance run makes on the drawer, recorded as it happens: cash in, cash out, which step made it,
 * which shift it belongs to, and a reference of its own. The close step computes what the drawer should hold from these
 * numbers alone - not from a figure the screen would have to show the cashier, which the blind rule forbids.
 *
 * The reference is what stops the same movement being counted twice, and the shift is what ties the money to the drawer
 * it came out of: a movement without either is refused by the ledger rather than summed.
 */
export type Movement = { kind: 'in' | 'out'; amount: number; what: string; ref: string; shiftId: string }

export function noteMovement(kind: Movement['kind'], amount: number, what: string, ref: string, shiftId: string) {
  appendFileSync('staging-day.jsonl', JSON.stringify({ kind, amount: Math.round(amount * 100) / 100, what, ref, shiftId }) + '\n')
}

/**
 * What the drawer holds now: the opening, plus cash in, minus cash out - walked movement by movement, so the balance
 * before and after each one is known. A missing movements file is refused: an absent file is not an empty drawer.
 */
export function expectedDrawer(opening: number): { expected: number; lines: Movement[]; ledger: Ledger } {
  const lines = readMovements('staging-day.jsonl')
  const ledger = drawerLedger(opening, lines)
  return { expected: ledger.expected, lines, ledger }
}

/** The venue's calendar day that contains an instant, as yyyy-mm-dd, so a screen's own day can be held against the window. */
export function venueDayOf(iso: string, timezone = 'Africa/Cairo'): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: timezone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(iso))
}

/**
 * A money screen must be showing the window's own days. The shared period control opens on the venue's today and takes no
 * URL parameter, so nothing but this check ties the screen to the window: if the browser's today ever drifts away from the
 * window, the run fails here and says so, instead of comparing two different periods and calling the difference a bug.
 */
export async function assertScreenPeriod(page: Page, screen: string) {
  const { from, to } = window()
  await expect(page.locator('input[type="date"][aria-label="من"]'), `${screen}: the from-day on the screen is not the window's`).toHaveValue(venueDayOf(from))
  await expect(page.locator('input[type="date"][aria-label="إلى"]'), `${screen}: the to-day on the screen is not the window's`).toHaveValue(venueDayOf(to))
}
