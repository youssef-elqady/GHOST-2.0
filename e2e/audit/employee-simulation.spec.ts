import { expect, test } from '@playwright/test'
import * as fs from 'node:fs'
import * as path from 'node:path'

/**
 * PHASE 1 — employee simulation, 30 simulated business days through the REAL API on a throwaway SQL Server database.
 *
 * One venue, one machine, three people (an admin and two cashiers). Every day is opened, operated and closed as an
 * employee would: opening balance from what the previous close left, device checks, sessions with pause/resume/
 * transfer, product sales, a recipe drink, stock intake, stocktake, cash expense and withdrawal, a handover between
 * cashiers, refunds (cashier quick refund and admin refund), and a close with a counted drawer.
 *
 * Independent bookkeeping: the script keeps its own ledger of every invoice, refund, cash movement and stock movement
 * and reconciles it against what the server reports. A difference is a finding, never silently absorbed.
 *
 * Scope honesty: real API + real SQL Server + guarded test clock. No browser UI in this file, no crash simulation,
 * no second process.
 */
const API = 'http://localhost:5153'
// The controllers' own route table, read from the source next to this spec: method + path, with route parameters
// normalised to :id so a real guid matches the declaration.
let routeCache: Set<string> | null = null
function routeTable(): Set<string> {
  if (routeCache) return routeCache
  const table = new Set<string>()
  try {
    const dir = path.resolve(process.cwd(), '..', 'backend', 'src', 'GHOST.API', 'Controllers')
    for (const file of fs.readdirSync(dir)) {
      const text = fs.readFileSync(path.join(dir, file), 'utf8')
      const base = /\[Route\("([^"]+)"\)\]/.exec(text)?.[1] ?? ''
      for (const m of text.matchAll(/\[Http(Get|Post|Put|Patch|Delete)(?:\("([^"]*)"\))?\]/g)) {
        const verb = m[1].toUpperCase()
        const seg = m[2] ?? ''
        table.add(normalise(`${verb} ${base}${seg ? '/' + seg : ''}`))
      }
    }
  } catch { /* the table is a hint, never a reason to fail the run by itself */ }
  routeCache = table
  return table
}
function normalise(route: string): string {
  const [verb, ...rest] = route.split(' ')
  return `${verb} ${rest.join(' ').replace(/\{[^}]+\}/g, ':id').replace(/\/+$/, '')}`
}
function routeExists(method: string, path: string): boolean {
  const table = routeTable()
  if (table.size === 0) return true
  const wanted = normalise(`${method.toUpperCase()} ${path.split('?')[0].replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, ':id')}`)
  return table.has(wanted)
}

const pw = process.env.E2E_PASSWORD ?? ''
const DAYS = Number(process.env.AUDIT_DAYS ?? 30)
const SEED = Number(process.env.AUDIT_SEED ?? 20261204)
const CAIRO_OFFSET_MIN = 120

function mulberry(seed: number) {
  return () => {
    seed |= 0
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}
const rand = mulberry(SEED)
const pick = <T,>(a: T[]): T => a[Math.floor(rand() * a.length)]
const between = (a: number, b: number) => a + Math.floor(rand() * (b - a + 1))
const r2 = (n: number) => Math.round(n * 100) / 100
const roundPound = (n: number) => Math.round(n)

type Res = { status: number; body: any }
type Check = { name: string; ok: boolean; detail: string }
type Finding = { id: string; severity: string; area: string; detail: string }
type Cash = { opening: number; cashSales: number; refunds: number; withdrawals: number; expenses: number; cashReceipts: number }

const checks: Check[] = []
const findings: Finding[] = []
const failures: string[] = []
const timings: Record<string, number[]> = {}
let seq = 0

function check(name: string, ok: boolean, detail = '') {
  checks.push({ name, ok, detail })
  if (!ok) findings.push({ id: `A-${String(++seq).padStart(3, '0')}`, severity: 'High', area: 'simulation', detail: `${name}: ${detail}` })
}
function note(id: string, severity: string, area: string, detail: string) {
  findings.push({ id, severity, area, detail })
}

test('30-day employee simulation reconciles', async ({ playwright }) => {
  const t0 = Date.now()
  test.setTimeout(50 * 60_000)
  const adminReq = await playwright.request.newContext()
  const staffReq = await playwright.request.newContext()
  const staff2Req = await playwright.request.newContext()
  let A = '', S1 = '', S2 = ''

  const call = async (who: 'A' | 'S1' | 'S2', method: 'get' | 'post' | 'put', path: string, data?: unknown): Promise<Res> => {
    const token = who === 'A' ? A : who === 'S1' ? S1 : S2
    const req = who === 'A' ? adminReq : who === 'S1' ? staffReq : staff2Req
    const started = Date.now()
    const res = await req.fetch(API + path, { method, data, headers: { Authorization: `Bearer ${token}`, 'X-GHOST-Request': '1' } })
    const key = `${method.toUpperCase()} ${path.replace(/[0-9a-f-]{36}/g, ':id').split('?')[0]}`
    ;(timings[key] ??= []).push(Date.now() - started)
    let body: any = null
    try { body = await res.json() } catch { body = null }
    return { status: res.status(), body }
  }

  // A body is only handed back when the call succeeded. A missing route, a refused request or an empty reply fails
  // here with the method, the path and the status - never later as a TypeError from .filter on a null body, which is
  // how a real answer got lost twice tonight. A 404 is also checked against the controllers' own route table, so a
  // path this spec guessed fails where it is guessed instead of accusing the product of returning nothing.
  const ok = async (who: 'A' | 'S1' | 'S2', method: 'get' | 'post' | 'put', path: string, data?: unknown): Promise<any> => {
    const r = await call(who, method, path, data)
    if (r.status >= 300) {
      const guessed = r.status === 404 && !routeExists(method, path) ? ' (no controller declares this route - the path is guessed)' : ''
      throw new Error(`${method.toUpperCase()} ${path} answered ${r.status}${guessed}: ${JSON.stringify(r.body)}`)
    }
    return r.body
  }
  const login = async (who: 'A' | 'S1' | 'S2', user: string, password: string) => {
    const req = who === 'A' ? adminReq : who === 'S1' ? staffReq : staff2Req
    const res = await req.post(`${API}/api/auth/login`, { data: { username: user, password }, headers: { 'X-GHOST-Request': '1' } })
    const body = await res.json().catch(() => null)
    if (!body?.accessToken) throw new Error(`login failed for ${user}: ${res.status()} ${JSON.stringify(body)}`)
    return body.accessToken as string
  }

  let now = 0
  // A token is issued against the clock the API is holding, so moving the clock past its lifetime makes every call after
  // it answer 401. The first adversarial run died exactly that way: logged in at real time, moved the clock three weeks
  // forward, and every call after that was unauthenticated. Re-issuing the identities inside setClock is the fix, and
  // setClock is the only way the clock moves, so no later edit can forget it.
  let tokenClock = 0
  const setClock = async (ms: number) => {
    now = ms
    const r = await call('A', 'post', '/api/test/clock', { utcNow: new Date(ms).toISOString() })
    if (r.status !== 200) throw new Error(`test clock unavailable (${r.status}); the API must run with GHOST_TEST_CLOCK=1 on a GHOST_E2E_ database`)
    if (ms - tokenClock > 10 * 60_000) {
      if (A) A = await login('A', 'e2e_admin', pw)
      if (S1) S1 = await login('S1', 'e2e_staff', pw)
      if (S2) S2 = await login('S2', cashier2Name, cashier2Password)
      tokenClock = ms
    }
  }
  const advance = async (minutes: number) => { await setClock(now + minutes * 60_000) }
  const dayStart = (d: number) => Date.UTC(2026, 10, 1, 9 - CAIRO_OFFSET_MIN / 60, 0, 0) + (d - 1) * 86_400_000
  const cairoDate = (ms: number) => new Date(ms + CAIRO_OFFSET_MIN * 60_000).toISOString().slice(0, 10)

  // ---------- identities
  A = await login('A', 'e2e_admin', pw)
  S1 = await login('S1', 'e2e_staff', pw)
  const users = await ok('A', 'get', '/api/users?pageSize=50')
  const staff1 = users.items.find((u: any) => u.userName === 'e2e_staff')
  if (!staff1) throw new Error('e2e_staff not found in the user list')
  const cashier2Name = 'audit_cashier2'
  const cashier2Password = 'Audit!Cashier2026'
  let staff2 = users.items.find((u: any) => u.userName === cashier2Name)
  if (!staff2) {
    const created = await call('A', 'post', '/api/users/staff', { userName: cashier2Name, fullName: 'موظف وردية ثانية', initialPassword: cashier2Password, welcomeName: 'أحمد' })
    if (created.status >= 300) failures.push(`could not create the second cashier: ${created.status} ${JSON.stringify(created.body)}`)
    staff2 = (await ok('A', 'get', '/api/users?pageSize=50')).items.find((u: any) => u.userName === cashier2Name)
  }
  if (staff2) S2 = await login('S2', cashier2Name, cashier2Password)

  // ---------- catalogue
  await setClock(dayStart(1))
  await call('A', 'post', '/api/devices/seed-defaults')
  const devices = (await ok('A', 'get', '/api/devices')).filter((d: any) => d.isActive)
  for (const d of devices) {
    const r = await call('A', 'put', `/api/devices/${d.id}/rates`, { rates: [{ playType: 'Single', hourlyRate: 40 }, { playType: 'Multi', hourlyRate: 55 }] })
    if (r.status >= 300) failures.push(`device rates ${d.name ?? d.id}: ${r.status} ${JSON.stringify(r.body)}`)
  }
  // Read the rates back AFTER writing them: the list fetched before the PUT still carried the old rates, so every
  // independent segment was priced at 0 and three correct bills looked like billing defects.
  const rateMap = new Map<string, number>()
  for (const d of (await call('A', 'get', '/api/devices')).body as any[]) {
    for (const r of d.rates ?? []) rateMap.set(`${d.id}|${r.playType}`, r.hourlyRate as number)
  }
  const rateFor = (deviceId: string, playType: string) => rateMap.get(`${deviceId}|${playType}`) ?? 0
  const unpriced = devices.filter((d: any) => rateFor(d.id, 'Single') <= 0 || rateFor(d.id, 'Multi') <= 0)
  if (unpriced.length) failures.push(`device rates were not readable back for ${unpriced.length} devices, so independent billing would price at 0`)

  type Prod = { id: string; name: string; price: number; stock: number; sold: number; recipePer?: number }
  const products: Prod[] = []
  const catalog: [string, string, number][] = [
    ['كولا', 'مشروبات', 15], ['مياه', 'مشروبات', 6], ['شيبسي', 'سناكس', 12], ['بسكويت', 'سناكس', 8],
    ['شاي', 'مشروبات ساخنة', 10], ['قهوة', 'مشروبات ساخنة', 20], ['عصير مانجو', 'مشروبات', 25], ['كيك', 'سناكس', 18],
  ]
  for (const [name, category, price] of catalog) {
    const p = await call('A', 'post', '/api/products', { name: `${name} أوديت`, category, unit: 'قطعة', salePrice: price, minStock: 5, trackStock: true })
    if (p.status >= 300) { failures.push(`create product ${name}: ${p.status} ${JSON.stringify(p.body)}`); continue }
    products.push({ id: p.body.id, name, price, stock: 0, sold: 0 })
  }
  const ing = await call('A', 'post', '/api/ingredients', { name: 'بن أوديت', unit: 'كجم' })
  if (ing.status >= 300) failures.push(`create ingredient: ${ing.status} ${JSON.stringify(ing.body)}`)
  let ingredientId: string | null = ing.status < 300 ? (ing.body?.id ?? ing.body?.productId ?? null) : null
  if (!ingredientId) {
    const rows = (await ok('A', 'get', '/api/ingredients')) as any[]
    ingredientId = Array.isArray(rows) ? (rows.find((r) => String(r.name).includes('بن أوديت'))?.id ?? null) : null
  }
  const recipePer = 0.02
  if (ingredientId) {
    const drink = await call('A', 'post', '/api/products', { name: 'كابتشينو أوديت', category: 'مشروبات ساخنة', unit: 'كوب', salePrice: 30, minStock: 0, trackStock: true })
    if (drink.status < 300) {
      const line = await call('A', 'put', `/api/products/${drink.body.id}/recipe/${ingredientId}`, { quantity: recipePer })
      if (line.status >= 300) failures.push(`set recipe line: ${line.status} ${JSON.stringify(line.body)}`)
      products.push({ id: drink.body.id, name: 'كابتشينو', price: 30, stock: 0, sold: 0, recipePer })
    } else failures.push(`create recipe drink: ${drink.status} ${JSON.stringify(drink.body)}`)
  }
  const stockable = products.filter((p) => !p.recipePer)
  // A made drink has no stock row of its own (the fix in 3e7d8f1): it is available while its ingredient is.
  const available = (p: Prod) => (p.recipePer ? ingredientStock >= p.recipePer : p.stock >= 1)

  // ---------- ledger
  type SaleRow = { id: string; total: number; kind: 'product' | 'session'; day: string; refunded: boolean; discount: number }
  const sales: SaleRow[] = []
  type ShiftRow = { day: string; staff: string; cash: Cash; serverExpected: number | null; actual: number; diff: number }
  const shiftRows: ShiftRow[] = []
  const perDay: Record<string, { gross: number; refunds: number; invoices: number }> = {}
  const billing: { expected: number; actual: number; label: string }[] = []
  const handovers: string[] = []
  const stocktakes: string[] = []
  let ingredientStock = 0
  let lastCloseActual: number | null = null
  let receiptsBornApproved = 0
  let stopped: string | null = null
  const recoveries: string[] = []

  // The Admin sees the drawer. A failed call is recorded as a status: "the call was refused" and "the server returned no
  // drawer" must never print the same way, because one is a spec bug and the other would be a money bug.
  const readDrawer = async (id: string) => {
    const r = await call('A', 'get', `/api/shifts/${id}/cash`)
    const body = r.body as any
    const expected = typeof body?.expectedCash === 'number' ? (body.expectedCash as number) : null
    return { status: r.status, expected, body }
  }

  const productStock = async () => {
    const list = (await ok('A', 'get', '/api/products')) as any[]
    return Object.fromEntries(list.map((p) => [p.id, p.stockQuantity as number]))
  }
  const ingredientStockNow = async () => {
    if (!ingredientId) return 0
    const rows = (await call('A', 'get', '/api/ingredients')).body as any[]
    const row = rows.find((r) => r.id === ingredientId)
    return row ? (row.stockQuantity as number) : 0
  }

  for (let d = 1; d <= DAYS; d++) {
    await setClock(dayStart(d))
    const date = cairoDate(now)
    perDay[date] = { gross: 0, refunds: 0, invoices: 0 }
    const dow = new Date(Date.UTC(2026, 10, 1) + (d - 1) * 86_400_000).getUTCDay()
    const weekend = dow === 5 || dow === 6
    const quiet = dow === 1 || dow === 2

    // ---- opening
    const venueToday = (await call('A', 'get', '/api/business-days/venue-today')).body
    check(`day ${d}: the venue date is the simulated date`, String(venueToday?.date).startsWith(date), `venue ${venueToday?.date} vs ${date}`)
    const openDay = await call('A', 'post', '/api/business-days/ensure-open')
    if (openDay.status >= 300) {
      stopped = `day ${d}: the venue could not open a business day (${openDay.status} ${JSON.stringify(openDay.body)}). The run stops here.`
      failures.push(stopped)
      break
    }
    const businessDayId = openDay.body.businessDayId
    // The drawer carries from one shift to the next: the day opens with exactly what the previous close left.
    const ledgerCarry = lastCloseActual ?? 0
    const openingScreen = await call('A', 'get', '/api/shifts/expected-opening')
    const screenAmount = typeof (openingScreen.body as any)?.amount === 'number' ? ((openingScreen.body as any).amount as number) : null
    if (screenAmount === null)
      note(`A-EO-${d}`, 'Low', 'cash', `day ${d}: the expected-opening screen returned no amount (HTTP ${openingScreen.status}, body ${JSON.stringify(openingScreen.body)}) while the previous close left ${ledgerCarry}`)
    else if (d > 1)
      check(`day ${d}: the opening screen shows what the previous close left`, Math.abs(screenAmount - ledgerCarry) < 0.011, `screen ${screenAmount} vs previous close ${ledgerCarry}`)
    // Day 1 has no previous close inside this run, and the drawer can already hold money the register knows about (a
    // seeded opening, or cash left before the audit started). Start the independent ledger from the screen's own amount
    // so both sides begin on the same number instead of the harness assuming zero and then disagreeing all day.
    let openingCash = d === 1 && screenAmount !== null ? screenAmount : ledgerCarry
    const availAtOpen = (await call('S1', 'get', '/api/devices')).body.filter((x: any) => x.status === 'Available')
    check(`day ${d}: every device is free before opening`, availAtOpen.length === devices.length, `${availAtOpen.length}/${devices.length} available`)

    let openShift = await call('S1', 'post', `/api/business-days/${businessDayId}/shifts`, { staffUserId: staff1.id, openingCash })
    if (openShift.status >= 300) {
      // The register told us what the drawer really holds. Record the disagreement, then open with the server's number so
      // one bad carry cannot cost the other twenty-nine days.
      const refusal = JSON.stringify(openShift.body ?? '')
      const held = /holds ([\d.]+)/.exec(refusal) ?? /closed at ([\d.]+)/.exec(refusal)
      if (held) {
        const serverDrawer = Number(held[1])
        note(`A-OPEN-${d}`, 'High', 'cash', `day ${d}: the register refused the opening with the cash the previous close left (${openingCash}) and says the drawer holds ${serverDrawer}`)
        openingCash = serverDrawer
        openShift = await call('S1', 'post', `/api/business-days/${businessDayId}/shifts`, { staffUserId: staff1.id, openingCash })
      }
    }
    if (openShift.status >= 300 && JSON.stringify(openShift.body ?? '').includes('already has an active open shift')) {
      // A shift left open by an earlier attempt on this same database. Close it as its owner and try the day once more,
      // so a leftover row cannot masquerade as thirty days of refusals.
      const cur = await call('S1', 'get', '/api/shifts/current')
      const leftover = cur.status === 200 ? (cur.body as any) : null
      const leftoverId = leftover?.id as string | undefined
      const leftoverDay = (leftover?.businessDayId as string | undefined) ?? businessDayId
      if (leftoverId) {
        const drawer = await readDrawer(leftoverId)
        const c = await call('S1', 'post', `/api/business-days/${leftoverDay}/shifts/${leftoverId}/close`, { actualCash: drawer.expected ?? 0, closingReason: 'وردية متروكة من محاولة سابقة' })
        recoveries.push(`day ${d}: closed a leftover open shift ${leftoverId} (drawer HTTP ${drawer.status}, close ${c.status})`)
        openShift = await call('S1', 'post', `/api/business-days/${businessDayId}/shifts`, { staffUserId: staff1.id, openingCash })
      }
    }
    if (openShift.status >= 300) {
      stopped = `day ${d}: the day could not open a shift (${openShift.status} ${JSON.stringify(openShift.body)}). The run stops here: repeating this refusal for the remaining days would report one cause as many failures.`
      failures.push(stopped)
      break
    }
    let shiftId = (openShift.body as any).shiftId as string
    if (!shiftId) { stopped = `day ${d}: the open-shift call succeeded but returned no shiftId: ${JSON.stringify(openShift.body)}`; failures.push(stopped); break }
    let who: 'S1' | 'S2' = 'S1'
    let cash: Cash = { opening: openingCash, cashSales: 0, refunds: 0, withdrawals: 0, expenses: 0, cashReceipts: 0 }

    // ---- stock intake for the day
    // The payment mode is explicit here and never inherited from who pressed the button: the API defaults a cashier's
    // receipt to on-credit and an admin's to paid-in-cash (StockReceiptsController.cs:50). A ledger that assumes cash
    // therefore disagrees with the drawer on every intake day by exactly the receipt total - which is what the first
    // audit run reported eleven times as a High product finding. Cash only enters the drawer ledger when the receipt
    // that was actually created says it was paid in cash.
    const drawerCash = () => r2(cash.opening + cash.cashSales - cash.refunds - cash.expenses - cash.withdrawals - cash.cashReceipts)
    const isCredit = (body: any) => String(body?.paymentTerms ?? '').toLowerCase().includes('credit')
    if (d === 1 || d % 3 === 0) {
      const lines = stockable.filter((p) => p.stock < 25).slice(0, between(2, 4)).map((p) => ({ p, qty: between(20, 40) }))
      if (lines.length) {
        const total = r2(lines.reduce((s, l) => s + l.qty * 8, 0))
        // Half the intake days pay from the drawer, the rest are on credit. A cash receipt is only attempted when the
        // drawer can cover it, because RecordCash refuses to take the drawer below zero.
        const payInCash = d % 2 === 1 && total <= drawerCash()
        const receiptBody = {
          shiftId, supplierName: pick(['مورد الخليج', 'مورد النيل', 'مورد الدلتا']), invoiceReference: `AUD-${d}`,
          onCredit: !payInCash,
          idempotencyKey: `audit-receipt-${d}`, items: lines.map((l) => ({ productId: l.p.id, quantity: l.qty, unitCost: 8 })),
        }
        let rc = await call(who, 'post', '/api/stock-receipts', receiptBody)
        if (rc.status >= 300 && payInCash) {
          // The drawer could not cover it after all: the same delivery goes on credit, which is what a cashier would do.
          rc = await call(who, 'post', '/api/stock-receipts', { ...receiptBody, onCredit: true, idempotencyKey: `audit-receipt-credit-${d}` })
        }
        if (rc.status === 403) {
          note(`A-RC-${d}`, 'Low', 'roles', `day ${d}: a cashier creating a stock receipt was refused (403); the intake went in as the Admin so the day still has stock`)
          rc = await call('A', 'post', '/api/stock-receipts', { ...receiptBody, idempotencyKey: `audit-receipt-admin-${d}` })
        }
        if (rc.status < 300) {
          // StockReceipt.Receive writes Status = Approved: a receipt is received the moment it is created, and the
          // approve endpoint is a second decision on something already decided.
          const status = String((rc.body as any)?.status ?? '')
          if (status.toLowerCase() === 'pending') {
            const ap = await call('A', 'post', `/api/stock-receipts/${rc.body.id}/approve`)
            if (ap.status >= 300) { failures.push(`day ${d}: approve receipt ${ap.status} ${JSON.stringify(ap.body)}`); continue }
          } else receiptsBornApproved++
          for (const l of lines) l.p.stock += l.qty
          // Follow the mode the server actually recorded, not the one the harness asked for.
          if (isCredit(rc.body)) {
            if (payInCash) note(`A-RCT-${d}`, 'Low', 'cash', `day ${d}: the drawer could not cover the intake (${total}) so it went on credit`)
          } else cash.cashReceipts += total
        } else failures.push(`day ${d}: create receipt ${rc.status} ${JSON.stringify(rc.body)}`)
      }
      if (ingredientId) {
        const ingPayInCash = d % 2 === 0 && 300 <= drawerCash()
        const ingBody = {
          shiftId, supplierName: 'مورد البن', invoiceReference: `AUD-ING-${d}`, onCredit: !ingPayInCash,
          idempotencyKey: `audit-ing-${d}`, items: [{ productId: ingredientId, quantity: 1, unitCost: 300 }],
        }
        let ir = await call(who, 'post', '/api/stock-receipts', ingBody)
        if (ir.status >= 300 && ingPayInCash) ir = await call(who, 'post', '/api/stock-receipts', { ...ingBody, onCredit: true, idempotencyKey: `audit-ing-credit-${d}` })
        if (ir.status === 403) ir = await call('A', 'post', '/api/stock-receipts', { ...ingBody, idempotencyKey: `audit-ing-admin-${d}` })
        if (ir.status < 300) {
          const status = String((ir.body as any)?.status ?? '')
          if (status.toLowerCase() === 'pending') {
            const ap = await call('A', 'post', `/api/stock-receipts/${ir.body.id}/approve`)
            if (ap.status >= 300) { failures.push(`day ${d}: approve ingredient receipt ${ap.status} ${JSON.stringify(ap.body)}`); continue }
          } else receiptsBornApproved++
          ingredientStock += 1
          if (!isCredit(ir.body)) cash.cashReceipts += 300
        } else note(`A-ING-${d}`, 'Medium', 'inventory', `an ingredient could not be received through the stock-intake path: ${ir.status} ${JSON.stringify(ir.body)}`)
      }
    }

    const sessionCount = weekend ? between(4, 6) : quiet ? between(1, 2) : between(2, 4)
    const saleCount = weekend ? between(6, 9) : quiet ? between(2, 3) : between(3, 6)

    // ---- sessions
    for (let s = 0; s < sessionCount; s++) {
      const freeNow = (await ok(who, 'get', '/api/devices')).filter((x: any) => x.status === 'Available')
      if (!freeNow.length) break
      const dev = pick(freeNow)
      const playType = pick(['Single', 'Multi'])
      const startRes = await call(who, 'post', '/api/sessions', { shiftId, deviceId: dev.id, playType })
      if (startRes.status >= 300) { note(`A-S-${d}-${s}`, 'High', 'sessions', `day ${d}: could not start a session on ${dev.name ?? dev.id}: ${startRes.status} ${JSON.stringify(startRes.body)}`); continue }
      const sessionId = startRes.body.sessionId as string
      const segments: { ms: number; rate: number }[] = []
      let segStart = now
      let rate = rateFor(dev.id, playType)
      const closeSeg = () => { if (now > segStart) segments.push({ ms: now - segStart, rate }); segStart = now }

      if (rand() < 0.3) {
        await advance(between(3, 10))
        const p = await call(who, 'post', `/api/sessions/${sessionId}/pause`)
        if (p.status < 300) {
          closeSeg()
          await advance(between(2, 8))
          const r = await call(who, 'post', `/api/sessions/${sessionId}/resume`)
          if (r.status >= 300) note(`A-P-${d}-${s}`, 'High', 'sessions', `day ${d}: resume after pause refused: ${r.status} ${JSON.stringify(r.body)}`)
          segStart = now
        } else note(`A-PA-${d}-${s}`, 'High', 'sessions', `day ${d}: pause refused: ${p.status} ${JSON.stringify(p.body)}`)
      }
      if (rand() < 0.15) {
        const others = (await call(who, 'get', '/api/devices')).body.filter((x: any) => x.status === 'Available')
        if (others.length) {
          const to = pick(others)
          closeSeg()
          const t = await call(who, 'post', `/api/sessions/${sessionId}/transfer`, { newDeviceId: to.id, playType })
          if (t.status < 300) rate = rateFor(to.id, playType)
          else note(`A-T-${d}-${s}`, 'High', 'sessions', `day ${d}: transfer refused: ${t.status} ${JSON.stringify(t.body)}`)
          segStart = now
        }
      }
      await advance(weekend ? between(30, 90) : between(15, 60))
      const done = await call(who, 'post', `/api/sessions/${sessionId}/complete`, { endShiftId: shiftId })
      if (done.status >= 300) { failures.push(`day ${d}: complete session ${done.status} ${JSON.stringify(done.body)}`); continue }
      closeSeg()
      // The server bills each segment's exact duration and rounds the sum once, half away from zero. The ledger's
      // segment times are the clock values it set; the server reads its own clock a moment later, so allow two seconds
      // of play per segment, which is the most a rounded pound can move at the rate in force.
      const rawBilled = segments.reduce((acc, sg) => acc + (sg.ms / 3_600_000) * sg.rate, 0)
      const tolBilled = segments.reduce((acc, sg) => acc + (2 / 3600) * sg.rate, 0)
      const expectedSession = roundPound(rawBilled)
      const lowBilled = roundPound(rawBilled - tolBilled)
      const highBilled = roundPound(rawBilled + tolBilled)
      const ck = await call(who, 'post', '/api/sales/checkout', { shiftId, items: [], sessionId, idempotencyKey: `audit-s-${d}-${s}-${sessionId}` })
      if (ck.status >= 300) { note(`A-C-${d}-${s}`, 'Critical', 'billing', `day ${d}: a completed session could not be invoiced: ${ck.status} ${JSON.stringify(ck.body)}`); continue }
      billing.push({ expected: expectedSession, actual: ck.body.total, label: `day ${d} session ${s}` })
      if (ck.body.total < lowBilled || ck.body.total > highBilled)
        note(`A-B-${d}-${s}`, 'High', 'billing', `day ${d}: session billed ${ck.body.total}; independent duration billing gives ${expectedSession} (tolerance ${lowBilled}..${highBilled}) from segments ${JSON.stringify(segments)}`)
      sales.push({ id: ck.body.id, total: ck.body.total, kind: 'session', day: date, refunded: false, discount: 0 })
      perDay[date].gross += ck.body.total; perDay[date].invoices++; cash.cashSales += ck.body.total
    }

    // ---- product sales
    for (let k = 0; k < saleCount; k++) {
      const maxQty = (p: Prod) => Math.min(3, Math.floor(p.recipePer ? ingredientStock / p.recipePer : p.stock))
      const avail = products.filter((p) => available(p) && maxQty(p) >= 1)
      if (!avail.length) break
      const lines = [...avail].sort(() => rand() - 0.5).slice(0, between(1, 3)).map((p) => ({ p, qty: between(1, maxQty(p)) }))
      const sub = r2(lines.reduce((acc, l) => acc + l.qty * l.p.price, 0))
      const pct = rand() < 0.15 ? pick([5, 10]) : 0
      const ck = await call(pct ? 'A' : who, 'post', '/api/sales/checkout', {
        shiftId, items: lines.map((l) => ({ productId: l.p.id, quantity: l.qty })),
        discount: pct ? { type: 'Percent', value: pct, reason: 'خصم أوديت' } : undefined,
        idempotencyKey: `audit-p-${d}-${k}`,
      })
      if (ck.status >= 300) { failures.push(`day ${d}: product sale ${ck.status} ${JSON.stringify(ck.body)}`); continue }
      const total = ck.body.total as number
      if (pct) {
        const raw = r2(sub * pct / 100)
        const candidates = [r2(sub - raw), Math.ceil(sub - raw), Math.floor(sub - raw)]
        if (!candidates.some((c) => Math.abs(c - total) < 0.011))
          note(`A-D-${d}-${k}`, 'Medium', 'billing', `day ${d}: ${pct}% off ${sub} produced ${total}; none of exact/up/down (${candidates.join(', ')}) matched`)
        else if (Math.abs(total - candidates[0]) > 0.011)
          note(`A-DR-${d}-${k}`, 'Low', 'billing', `day ${d}: a ${pct}% discount on ${sub} was rounded from ${candidates[0]} to ${total} (rule to confirm with the owner)`)
      } else if (Math.abs(total - sub) > 0.011) note(`A-T-${d}-${k}`, 'High', 'billing', `day ${d}: invoice ${total} but the lines add to ${sub}`)
      sales.push({ id: ck.body.id, total, kind: 'product', day: date, refunded: false, discount: r2(sub - total) })
      perDay[date].gross += total; perDay[date].invoices++; cash.cashSales += total
      for (const l of lines) { l.p.sold += l.qty; if (l.p.recipePer) ingredientStock = r2(ingredientStock - l.p.recipePer * l.qty); else l.p.stock -= l.qty }

      if (rand() < 0.08) {
        // The invoice's own creator refunds it, not whoever is holding the till: a discounted sale is written by the
        // Admin, and the product refuses a refund from anyone else ("You can refund only your own invoices").
        const rf = await call(pct ? 'A' : who, 'post', `/api/sales/${ck.body.id}/refund`, { reason: 'غلط في الطلب', returnToStock: true })
        if (rf.status < 300) {
          sales[sales.length - 1].refunded = true; perDay[date].refunds += total; cash.refunds += total
          // A refund returns packaged goods to stock. A made drink is not a stock item: nothing comes back for it.
          for (const l of lines) if (!l.p.recipePer) l.p.stock += l.qty
        } else note(`A-SR-${d}-${k}`, 'Medium', 'refunds', `day ${d}: the invoice's own creator could not refund it: ${rf.status} ${JSON.stringify(rf.body)}`)
      } else if (rand() < 0.06) {
        const back = rand() < 0.5
        // Two minutes: inside his five-minute rule. The window itself is tested once a month below.
        await advance(2)
        const rf = await call('A', 'post', `/api/sales/${ck.body.id}/refund`, { reason: 'استرجاع إداري', returnToStock: back })
        if (rf.status < 300) {
          sales[sales.length - 1].refunded = true; perDay[date].refunds += total; cash.refunds += total
          if (back) for (const l of lines) if (!l.p.recipePer) l.p.stock += l.qty
        } else note(`A-AR-${d}-${k}`, 'Medium', 'refunds', `day ${d}: admin refund refused: ${rf.status} ${JSON.stringify(rf.body)}`)
      }
    }

    // ---- his five-minute rule, verified once a month rather than reported as a finding every day
    if (d === 15) {
      const victim = sales.find((x) => x.kind === 'product' && !x.refunded)
      if (victim) {
        await advance(7)
        const late = await call('A', 'post', `/api/sales/${victim.id}/refund`, { reason: 'استرجاع متأخر', returnToStock: false })
        check('day 15: a refund after five minutes is refused for the Admin too', late.status >= 400, `status ${late.status} ${JSON.stringify(late.body)?.slice(0, 120)}`)
        await advance(-7)
      }
    }

    // ---- cash expense and withdrawal
    if (rand() < 0.4) {
      const amount = pick([20, 35, 50])
      const ex = await call(who, 'post', `/api/shifts/${shiftId}/cash/expenses`, { amount, category: 'نثريات', reason: 'مصروف يومي', idempotencyKey: `audit-exp-${d}` })
      if (ex.status < 300) cash.expenses += amount
      else note(`A-E-${d}`, 'Medium', 'cash', `day ${d}: recording a cash expense failed: ${ex.status} ${JSON.stringify(ex.body)}`)
    }
    if (rand() < 0.25) {
      const amount = pick([25, 40])
      const wd = await call(who, 'post', `/api/shifts/${shiftId}/cash/withdrawals`, { amount, category: 'Other', reason: 'سحب أوديت', idempotencyKey: `audit-wd-${d}` })
      if (wd.status < 300) cash.withdrawals += amount
      else note(`A-W-${d}`, 'Medium', 'cash', `day ${d}: recording a withdrawal failed: ${wd.status} ${JSON.stringify(wd.body)}`)
    }

    // ---- handover: cashier A closes, cashier B opens and receives the drawer
    if (d % 7 === 0 && S2) {
      await advance(30)
      const drawer1 = await readDrawer(shiftId)
      const serverExpected1 = drawer1.expected
      const ledger1 = r2(cash.opening + cash.cashSales - cash.refunds - cash.expenses - cash.withdrawals - cash.cashReceipts)
      check(`day ${d}: the drawer the server expects equals the independent ledger (handover close)`, serverExpected1 !== null && Math.abs(serverExpected1 - ledger1) < 0.011, `drawer call HTTP ${drawer1.status}, server ${serverExpected1} vs ledger ${ledger1} | server opening ${(drawer1.body as any)?.openingCash} in ${(drawer1.body as any)?.totalIn} out ${(drawer1.body as any)?.totalOut} | ledger opening ${cash.opening} sales ${cash.cashSales} refunds ${cash.refunds} expenses ${cash.expenses} withdrawals ${cash.withdrawals} receipts ${cash.cashReceipts}`)
      const close1 = await call(who, 'post', `/api/business-days/${businessDayId}/shifts/${shiftId}/close`, { actualCash: serverExpected1 ?? ledger1 })
      if (close1.status >= 300) {
        stopped = `day ${d}: the handover close was refused (${close1.status} ${JSON.stringify(close1.body)}). The run stops here rather than leave a shift open for the next day to trip over.`
        failures.push(stopped)
        break
      }
      shiftRows.push({ day: date, staff: 'cashier1', cash, serverExpected: serverExpected1, actual: serverExpected1 ?? ledger1, diff: 0 })
      const carry = serverExpected1 ?? ledger1
      const open2 = await call('S2', 'post', `/api/business-days/${businessDayId}/shifts`, { staffUserId: staff2.id, openingCash: carry })
      if (open2.status >= 300) { note(`A-H-${d}`, 'High', 'handover', `day ${d}: the second cashier could not open a shift in the same business day: ${open2.status} ${JSON.stringify(open2.body)}`); continue }
      const ack = await call('A', 'post', `/api/shifts/${(open2.body as any).shiftId}/cash/handover/acknowledge`, { fromShiftId: shiftId, receivedCash: carry, note: 'تسليم وردية' })
      handovers.push(`day ${d}: acknowledge ${ack.status}`)
      if (ack.status >= 300) note(`A-HA-${d}`, 'High', 'handover', `day ${d}: acknowledging the handover failed: ${ack.status} ${JSON.stringify(ack.body)}`)
      shiftId = (open2.body as any).shiftId
      who = 'S2'
      // The handover rule: the incoming shift's opening cash must equal the cash it received, so the drawer keeps one balance.
      cash = { opening: carry, cashSales: 0, refunds: 0, withdrawals: 0, expenses: 0, cashReceipts: 0 }
      for (let k = 0; k < between(1, 3); k++) {
        const avail = products.filter(available)
        if (!avail.length) break
        const p = pick(avail)
        const ck = await call('S2', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: p.id, quantity: 1 }], idempotencyKey: `audit-h-${d}-${k}` })
        if (ck.status >= 300) { failures.push(`day ${d}: sale on the handover shift ${ck.status} ${JSON.stringify(ck.body)}`); continue }
        sales.push({ id: ck.body.id, total: ck.body.total, kind: 'product', day: date, refunded: false, discount: 0 })
        perDay[date].gross += ck.body.total; perDay[date].invoices++; cash.cashSales += ck.body.total
        p.sold += 1
        if (p.recipePer) ingredientStock = r2(ingredientStock - p.recipePer)
        else p.stock -= 1
      }
    }

    // ---- stocktake on the 10th, 20th and 30th day
    if (d % 10 === 0) {
      const st = await call('A', 'post', '/api/stocktakes')
      if (st.status < 300) {
        const id = st.body.id ?? st.body.stocktakeId
        // Count every line the server put on the sheet, not a list the harness invented: a line the sheet asks for and
        // the harness skips stays uncounted and blocks the approval. On a blind sheet the system quantity is hidden, so
        // the register's own stock stands in for it.
        const sheet = await call('A', 'get', `/api/stocktakes/${id}`)
        const items = (((sheet.body as any)?.items ?? []) as any[])
        const register = await productStock()
        const counts = items.map((i) => ({
          productId: i.productId as string,
          quantity: Math.max(0, Number(i.systemQuantity ?? register[i.productId] ?? 0) - (i.productId === stockable[0]?.id ? 1 : 0)),
        }))
        const c1 = await call(who, 'put', `/api/stocktakes/${id}/counts`, { counts })
        const sub = await call(who, 'post', `/api/stocktakes/${id}/submit`)
        const ap = await call('A', 'post', `/api/stocktakes/${id}/approve`, { note: 'جرد أوديت' })
        stocktakes.push(`day ${d}: ${counts.length} lines, counts ${c1.status}, submit ${sub.status}, approve ${ap.status}`)
        if (ap.status < 300) {
          if (stockable[0]) stockable[0].stock = Math.max(0, stockable[0].stock - 1)
        } else {
          note(`A-ST-${d}`, 'High', 'inventory', `day ${d}: stocktake could not be approved: ${ap.status} ${JSON.stringify(ap.body)}`)
          // A sheet left behind blocks every later one. Clear it here so one bad stocktake cannot cost days 20 and 30.
          const rj = await call('A', 'post', `/api/stocktakes/${id}/reject`, { reason: 'جرد أوديت لم يكتمل' })
          if (rj.status >= 300) note(`A-STR-${d}`, 'High', 'inventory', `day ${d}: the unapproved stocktake could not be rejected either: ${rj.status} ${JSON.stringify(rj.body)}`)
        }
      } else note(`A-STS-${d}`, 'High', 'inventory', `day ${d}: a stocktake could not be started: ${st.status} ${JSON.stringify(st.body)}`)
    }

    // ---- closing the last shift of the day
    await advance(20)
    const drawer = await readDrawer(shiftId)
    const serverExpected = drawer.expected
    const ledger = r2(cash.opening + cash.cashSales - cash.refunds - cash.expenses - cash.withdrawals - cash.cashReceipts)
    check(`day ${d}: the drawer the server expects equals the independent ledger`, serverExpected !== null && Math.abs(serverExpected - ledger) < 0.011, `drawer call HTTP ${drawer.status}, server ${serverExpected} vs ledger ${ledger} | server opening ${(drawer.body as any)?.openingCash} in ${(drawer.body as any)?.totalIn} out ${(drawer.body as any)?.totalOut} | ledger opening ${cash.opening} sales ${cash.cashSales} refunds ${cash.refunds} expenses ${cash.expenses} withdrawals ${cash.withdrawals} receipts ${cash.cashReceipts}`)
    const countedDiff = rand() < 0.2 ? pick([-15, -5, 5, 10]) : 0
    const actual = r2((serverExpected ?? ledger) + countedDiff)
    const close = await call(who, 'post', `/api/business-days/${businessDayId}/shifts/${shiftId}/close`, { actualCash: actual, closingReason: countedDiff ? 'فرق في العد' : undefined })
    if (close.status >= 300) {
      stopped = `day ${d}: the close was refused (${close.status} ${JSON.stringify(close.body)}). The run stops here rather than leave a shift open for the next day to trip over.`
      failures.push(stopped)
      break
    }
    shiftRows.push({ day: date, staff: who === 'S1' ? 'cashier1' : 'cashier2', cash, serverExpected, actual, diff: countedDiff })
    lastCloseActual = actual

    // ---- end-of-day checks
    const openNow = await call(who, 'get', '/api/shifts/current')
    check(`day ${d}: no shift is left open after the close`, openNow.status === 404, `status ${openNow.status}`)
    const devNow = (await call('S1', 'get', '/api/devices')).body.filter((x: any) => x.status !== 'Available')
    check(`day ${d}: every device is free after the close`, devNow.length === 0, `${devNow.length} not available: ${JSON.stringify(devNow.map((x: any) => x.name ?? x.id))}`)
    const daily = (await call('A', 'get', `/api/reports/daily?from=${encodeURIComponent(new Date(now - 86_400_000).toISOString())}&to=${encodeURIComponent(new Date(now + 86_400_000).toISOString())}`)).body as any[]
    const dayRow = Array.isArray(daily) ? daily.find((r) => String(r.date).startsWith(date)) : null
    if (dayRow) check(`day ${d}: the daily report shows the day's invoices`, dayRow.invoices === perDay[date].invoices, `server ${dayRow.invoices} vs ledger ${perDay[date].invoices}`)
    else note(`A-DR-${d}`, 'High', 'reports', `day ${d}: the daily report has no row for ${date}`)

    if (d % 5 === 0) console.log(`AUDIT day ${d}/${DAYS} invoices ${sales.length} findings ${findings.length} failures ${failures.length}`)
  }

  // ---------- monthly reconciliation
  check('month: the run reached day 30', stopped === null, stopped ?? 'all thirty days ran')
  const from = new Date(dayStart(1) - 86_400_000).toISOString()
  const to = new Date(dayStart(DAYS) + 2 * 86_400_000).toISOString()
  const q = `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`
  const paidTotal = r2(sales.reduce((s, x) => s + x.total, 0))
  const refundedTotal = r2(sales.filter((x) => x.refunded).reduce((s, x) => s + x.total, 0))
  const dash = (await call('A', 'get', `/api/reports/dashboard?${q}`)).body
  const dailyAll = (await call('A', 'get', `/api/reports/daily?${q}`)).body as any[]
  const shiftReport = (await call('A', 'get', `/api/reports/shifts?${q}`)).body as any[]
  const stockNow = await productStock()
  const ingNow = await ingredientStockNow()
  const profit = (await call('A', 'get', `/api/reports/profit?${q}`)).body
  const gaps = (await call('A', 'get', '/api/reports/invoice-number-gaps')).body

  check('month: dashboard gross = sum of every invoice', Math.abs((dash?.grossRevenue ?? -1) - paidTotal) < 0.05, `server ${dash?.grossRevenue} vs ledger ${paidTotal}`)
  check('month: dashboard refunds = sum of refunded invoices', Math.abs((dash?.refunds ?? -1) - refundedTotal) < 0.05, `server ${dash?.refunds} vs ledger ${refundedTotal}`)
  check('month: dashboard net = gross - refunds', Math.abs((dash?.netRevenue ?? -1) - (dash?.grossRevenue - dash?.refunds)) < 0.05, `net ${dash?.netRevenue}`)
  check('month: invoice count', dash?.invoiceCount === sales.length, `server ${dash?.invoiceCount} vs ledger ${sales.length}`)
  const dailySum = Array.isArray(dailyAll) ? r2(dailyAll.reduce((s, r) => s + (r.revenue ?? 0), 0)) : -1
  check('month: the daily rows add up to the dashboard gross', Math.abs(dailySum - (dash?.grossRevenue ?? -2)) < 0.05, `daily ${dailySum} vs dashboard ${dash?.grossRevenue}`)
  check('month: one closed shift row per shift that ran', Array.isArray(shiftReport) && shiftReport.filter((r) => r.status === 'Closed').length === shiftRows.length, `server ${Array.isArray(shiftReport) ? shiftReport.filter((r: any) => r.status === 'Closed').length : 'n/a'} vs ledger ${shiftRows.length}`)
  const serverDiff = Array.isArray(shiftReport) ? r2(shiftReport.reduce((s, r) => s + (r.cashDifference ?? r.difference ?? 0), 0)) : 0
  const ledgerDiff = r2(shiftRows.reduce((s, x) => s + x.diff, 0))
  check('month: the cash differences in the report equal the counted differences', Math.abs(serverDiff - ledgerDiff) < 0.05, `server ${serverDiff} vs ledger ${ledgerDiff}`)
  for (const p of products) {
    const n = stockNow[p.id]
    check(`month: stock of ${p.name}`, n === p.stock, `server ${n} vs ledger ${p.stock}`)
  }
  if (ingredientId) check('month: the recipe drink consumed exactly its ingredient per cup', Math.abs(ingNow - ingredientStock) < 0.005, `server ${ingNow} vs ledger ${ingredientStock}`)
  check('month: no operation failed during the run', failures.length === 0, `${failures.length} failures`)

  const report = {
    phase: 1, seed: SEED, days: DAYS, daysCompleted: new Set(shiftRows.map((r) => r.day)).size,
    stoppedEarly: stopped, recoveries,
    elapsedSeconds: Math.round((Date.now() - t0) / 1000),
    counts: {
      invoices: sales.length, sessionInvoices: sales.filter((s) => s.kind === 'session').length,
      productInvoices: sales.filter((s) => s.kind === 'product').length, refunds: sales.filter((s) => s.refunded).length,
      shifts: shiftRows.length, handovers: handovers.length, stocktakes: stocktakes.length,
      receiptsBornApproved,
    },
    money: { paidTotal, refundedTotal, net: r2(paidTotal - refundedTotal) },
    dashboard: { gross: dash?.grossRevenue, refunds: dash?.refunds, net: dash?.netRevenue, invoices: dash?.invoiceCount },
    profit: profit ?? null, invoiceGaps: gaps ?? null,
    checks: checks.map((c) => ({ name: c.name, ok: c.ok, detail: c.detail })),
    findings, failures: failures.slice(0, 60), handovers, stocktakes, recoveries,
    billingMismatches: billing.filter((b) => Math.abs(b.expected - b.actual) > 0.001).slice(0, 20),
    perDay,
    apiTimingsMs: Object.fromEntries(Object.entries(timings).map(([k, v]) => {
      const s = [...v].sort((a, b) => a - b)
      return [k, { n: s.length, p50: s[Math.floor(s.length / 2)], max: s[s.length - 1] }]
    })),
    scope: 'Real API + real SQL Server + guarded test clock. No browser UI in this file. No crash or multi-process simulation.',
  }
  fs.mkdirSync('audit-results', { recursive: true })
  fs.writeFileSync('audit-results/phase1-employee-simulation.json', JSON.stringify(report, null, 2))
  const md = [
    '# Phase 1 — 30-day employee simulation', '',
    `Days ${DAYS}, seed ${SEED}. Invoices ${sales.length} (sessions ${report.counts.sessionInvoices}, products ${report.counts.productInvoices}), refunds ${report.counts.refunds}, shifts ${shiftRows.length}, handovers ${handovers.length}, stocktakes ${stocktakes.length}.`,
    `Paid ${paidTotal}, refunded ${refundedTotal}, net ${r2(paidTotal - refundedTotal)}. Dashboard gross ${dash?.grossRevenue}, refunds ${dash?.refunds}, invoices ${dash?.invoiceCount}.`, '',
    '## Checks', ...checks.map((c) => `- ${c.ok ? 'PASS' : 'FAIL'} ${c.name}: ${c.detail}`),
    '', '## Findings', ...(findings.length ? findings.map((f) => `- ${f.id} [${f.severity}] ${f.area}: ${f.detail}`) : ['none']),
    '', '## Failures', ...(failures.length ? failures.slice(0, 60).map((f) => `- ${f}`) : ['none']),
  ]
  fs.writeFileSync('audit-results/phase1-employee-simulation.md', md.join('\n'))
  console.log('AUDIT PHASE1 REPORT\n' + md.join('\n'))
  expect(failures, 'operations that could not be completed at all').toEqual([])
})
