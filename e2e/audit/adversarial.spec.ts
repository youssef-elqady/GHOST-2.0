import { test } from '@playwright/test'
import * as fs from 'node:fs'

/**
 * PHASE 2 — adversarial and failure simulation against the REAL API on a throwaway SQL Server database.
 *
 * Each attack is one row: what was attempted, what the server did, and whether that is a protection or a hole.
 * A hole is recorded as a finding and does NOT abort the run, so one run reports every hole it found.
 *
 * Scope honesty: HTTP-level attacks only. No process kill, no database disconnect, no clock skew beyond the guarded
 * test clock, no second physical machine. Those stay unexecuted and are listed in the report as unexecuted.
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

type Outcome = { id: string; attack: string; expected: string; status: number; actual: string; protected: boolean; severity: string }
const outcomes: Outcome[] = []
const notes: string[] = []
let n = 0

function record(attack: string, expected: string, status: number, actual: string, isProtected: boolean, severity = 'High') {
  outcomes.push({ id: `B-${String(++n).padStart(3, '0')}`, attack, expected, status, actual, protected: isProtected, severity: isProtected ? 'none' : severity })
}

test('adversarial phase', async ({ playwright }) => {
  test.setTimeout(40 * 60_000)
  const adminReq = await playwright.request.newContext()
  const staffReq = await playwright.request.newContext()
  let A = '', S = ''

  const call = async (who: 'A' | 'S' | 'NONE', method: 'get' | 'post' | 'put', path: string, data?: unknown, rawToken?: string) => {
    const token = rawToken ?? (who === 'A' ? A : who === 'S' ? S : '')
    const req = who === 'A' ? adminReq : staffReq
    const res = await req.fetch(API + path, { method, data, headers: token ? { Authorization: `Bearer ${token}`, 'X-GHOST-Request': '1' } : { 'X-GHOST-Request': '1' } })
    let body: any = null
    try { body = await res.json() } catch { body = null }
    return { status: res.status(), body }
  }

  // A body is only handed back when the call succeeded. A missing route, a refused request or an empty reply fails
  // here with the method, the path and the status - never later as a TypeError from .filter on a null body, which is
  // how a real answer got lost twice tonight. A 404 is also checked against the controllers' own route table, so a
  // path this spec guessed fails where it is guessed instead of accusing the product of returning nothing.
  const ok = async (who: 'A' | 'S' | 'NONE', method: 'get' | 'post' | 'put', path: string, data?: unknown): Promise<any> => {
    const r = await call(who, method, path, data)
    if (r.status >= 300) {
      const guessed = r.status === 404 && !routeExists(method, path) ? ' (no controller declares this route - the path is guessed)' : ''
      throw new Error(`${method.toUpperCase()} ${path} answered ${r.status}${guessed}: ${JSON.stringify(r.body)}`)
    }
    return r.body
  }
  const login = async (user: string, password: string) => {
    const res = await staffReq.post(`${API}/api/auth/login`, { data: { username: user, password }, headers: { 'X-GHOST-Request': '1' } })
    const body = await res.json().catch(() => null)
    if (!body?.accessToken) throw new Error(`login failed for ${user}: ${res.status()}`)
    return body.accessToken as string
  }

  let now = Date.UTC(2026, 11, 15, 7, 0, 0) // 09:00 Cairo, 15 Dec 2026
  // A token is issued against the clock the API is holding, so a forward clock move past its lifetime makes every call
  // after it answer 401 - which is how this phase died on GET /api/devices: it logged in at real time, then set the clock
  // to 15 Dec 2026. Re-issuing inside setClock is the fix, and setClock is the only way the clock moves, so no later edit
  // can forget it.
  let tokenClock = 0
  const setClock = async (ms: number) => {
    now = ms
    const r = await call('A', 'post', '/api/test/clock', { utcNow: new Date(ms).toISOString() })
    if (r.status !== 200) throw new Error(`test clock unavailable (${r.status})`)
    if (ms - tokenClock > 10 * 60_000) {
      if (A) A = await login('e2e_admin', pw)
      if (S) S = await login('e2e_staff', pw)
      tokenClock = ms
    }
  }

  A = await login('e2e_admin', pw)
  S = await login('e2e_staff', pw)
  await setClock(now)
  await call('A', 'post', '/api/devices/seed-defaults')
  const devices = (await ok('A', 'get', '/api/devices')).filter((d: any) => d.isActive)
  for (const d of devices) await call('A', 'put', `/api/devices/${d.id}/rates`, { rates: [{ playType: 'Single', hourlyRate: 60 }, { playType: 'Multi', hourlyRate: 80 }] })
  const mk = async (name: string, price: number, stock: number) => {
    const p = await call('A', 'post', '/api/products', { name, category: 'اختبار', unit: 'قطعة', salePrice: price, minStock: 1, trackStock: true })
    if (p.status >= 300) throw new Error(`product ${name}: ${p.status} ${JSON.stringify(p.body)}`)
    return p.body.id as string
  }
  const cheap = await mk('مياه اختبار', 6, 0)
  const scarce = await mk('سلعة نادرة', 20, 0)
  const big = await mk('سلعة كبيرة', 30, 0)

  const users = (await call('A', 'get', '/api/users?pageSize=50')).body.items
  const me = users.find((u: any) => u.userName === 'e2e_staff')
  const day = await call('A', 'post', '/api/business-days/ensure-open')
  const businessDayId = day.body.businessDayId
  // The drawer carries from the previous shift, so the shift opens with what the register says it holds. A literal here
  // is what stopped this phase on "The drawer holds 7949.00 from the previous shift. Open with that amount."
  const openingScreen = await call('A', 'get', '/api/shifts/expected-opening')
  const openingCash = typeof (openingScreen.body as any)?.amount === 'number' ? ((openingScreen.body as any).amount as number) : 0
  const shiftRes = await call('S', 'post', `/api/business-days/${businessDayId}/shifts`, { staffUserId: me.id, openingCash })
  if (shiftRes.status >= 300) throw new Error(`open shift: ${shiftRes.status} ${JSON.stringify(shiftRes.body)}`)
  // The open-shift route answers { shiftId }. Reading .id here is what made every shift-scoped call answer 403 in the
  // first Phase 1 run: an undefined shift id fails the ownership check before the handler is ever reached.
  const shiftId = shiftRes.body.shiftId as string
  if (!shiftId) throw new Error(`open shift returned no shiftId: ${JSON.stringify(shiftRes.body)}`)

  // stock in
  const rc = await call('S', 'post', '/api/stock-receipts', { shiftId, supplierName: 'مورد اختبار', invoiceReference: 'ADV-1', idempotencyKey: 'adv-receipt-1', items: [{ productId: cheap, quantity: 10, unitCost: 3 }, { productId: scarce, quantity: 1, unitCost: 10 }, { productId: big, quantity: 5, unitCost: 12 }] })
  const receiptId = rc.body?.id
  await call('A', 'post', `/api/stock-receipts/${receiptId}/approve`)

  const invoiceCount = async () => {
    const r = await call('A', 'get', `/api/sales?shiftId=${shiftId}&pageSize=200`)
    return (r.body?.total ?? r.body?.items?.length ?? 0) as number
  }
  const stockOf = async (id: string) => {
    const list = (await call('A', 'get', '/api/products')).body as any[]
    return (list.find((p) => p.id === id)?.stockQuantity ?? -1) as number
  }

  // ---------- 1. repeated actions / idempotency
  const key = 'adv-checkout-dup-1'
  const first = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 2 }], idempotencyKey: key })
  const second = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 2 }], idempotencyKey: key })
  const afterDup = await invoiceCount()
  record('the same checkout submitted twice with one idempotency key', 'one invoice only', second.status, `first ${first.status} (${first.body?.id ?? first.body?.error}), second ${second.status} (${second.body?.id ?? second.body?.error}), invoices on the shift ${afterDup}`, afterDup === 1, 'Critical')

  const stockAfterDup = await stockOf(cheap)
  record('the duplicate checkout must not take stock twice', 'stock 8 after selling 2 of 10', 200, `stock ${stockAfterDup}`, stockAfterDup === 8, 'Critical')

  const dupSameKeyDiffItems = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: big, quantity: 1 }], idempotencyKey: key })
  record('the same idempotency key reused with a different basket', 'refused, never a silent second invoice', dupSameKeyDiffItems.status, `${dupSameKeyDiffItems.status} ${JSON.stringify(dupSameKeyDiffItems.body)?.slice(0, 160)}`, dupSameKeyDiffItems.status >= 400 || (await invoiceCount()) === 1, 'High')

  // ---------- 2. invalid business operations
  const neg = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: -3 }], idempotencyKey: 'adv-neg' })
  record('selling a negative quantity', 'refused', neg.status, JSON.stringify(neg.body)?.slice(0, 160) ?? '', neg.status >= 400)

  const zero = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 0 }], idempotencyKey: 'adv-zero' })
  record('selling a zero quantity', 'refused', zero.status, JSON.stringify(zero.body)?.slice(0, 160) ?? '', zero.status >= 400)

  const oversell = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: scarce, quantity: 2 }], idempotencyKey: 'adv-over' })
  record('selling two when one is in stock', 'refused', oversell.status, JSON.stringify(oversell.body)?.slice(0, 160) ?? '', oversell.status >= 400, 'Critical')

  const emptyInvoice = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [], idempotencyKey: 'adv-empty' })
  record('an invoice with no items and no session', 'refused', emptyInvoice.status, JSON.stringify(emptyInvoice.body)?.slice(0, 160) ?? '', emptyInvoice.status >= 400)

  await call('A', 'post', `/api/products/${big}/disable`)
  const disabled = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: big, quantity: 1 }], idempotencyKey: 'adv-disabled' })
  record('selling a disabled product', 'refused', disabled.status, JSON.stringify(disabled.body)?.slice(0, 160) ?? '', disabled.status >= 400)
  await call('A', 'post', `/api/products/${big}/enable`)

  const staffDiscount = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 2 }], discount: { type: 'Percent', value: 5, reason: 'خصم موظف' }, idempotencyKey: 'adv-staff-disc' })
  record('a cashier giving a discount', 'refused (Admin only)', staffDiscount.status, JSON.stringify(staffDiscount.body)?.slice(0, 200) ?? '', staffDiscount.status >= 400, 'Critical')

  const overDiscount = await call('A', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 2 }], discount: { type: 'Percent', value: 90, reason: 'خصم زائد' }, idempotencyKey: 'adv-over-disc' })
  record('an Admin giving 90% when the cap is 10%', 'refused', overDiscount.status, JSON.stringify(overDiscount.body)?.slice(0, 200) ?? '', overDiscount.status >= 400)

  const freeInvoice = await call('A', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 1 }], discount: { type: 'Percent', value: 100, reason: 'مجاني' }, idempotencyKey: 'adv-free' })
  record('a 100% discount producing a zero invoice while the setting forbids it', 'refused', freeInvoice.status, JSON.stringify(freeInvoice.body)?.slice(0, 200) ?? '', freeInvoice.status >= 400)

  const shortCash = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 1 }], amountReceived: 1, idempotencyKey: 'adv-short' })
  record('cash handed over smaller than the total, no debt requested', 'refused', shortCash.status, JSON.stringify(shortCash.body)?.slice(0, 200) ?? '', shortCash.status >= 400, 'Critical')

  const debtNoName = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 1 }], amountReceived: 1, allowDebt: true, idempotencyKey: 'adv-debt' })
  record('a short payment with AllowDebt but no customer name', 'refused (a debt needs a named person)', debtNoName.status, JSON.stringify(debtNoName.body)?.slice(0, 200) ?? '', debtNoName.status >= 400)

  const change = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 1 }], amountReceived: 100, idempotencyKey: 'adv-change' })
  const changePaid = change.body?.paidTotal ?? change.body?.total
  record('cash larger than the total', 'accepted, and only the total goes in the drawer', change.status, `status ${change.status}, paid ${changePaid}, total ${change.body?.total}`, change.status < 300 && changePaid === change.body?.total)

  // ---------- 3. sessions
  const dev = devices[0]
  const s1 = await call('S', 'post', '/api/sessions', { shiftId, deviceId: dev.id, playType: 'Single' })
  const s2 = await call('S', 'post', '/api/sessions', { shiftId, deviceId: dev.id, playType: 'Single' })
  record('starting a second session on an occupied device', 'refused', s2.status, JSON.stringify(s2.body)?.slice(0, 160) ?? '', s2.status >= 400, 'Critical')

  const sessionId = s1.body?.sessionId
  await setClock(now + 40 * 60_000)
  const done1 = await call('S', 'post', `/api/sessions/${sessionId}/complete`, { endShiftId: shiftId })
  const done2 = await call('S', 'post', `/api/sessions/${sessionId}/complete`, { endShiftId: shiftId })
  record('completing the same session twice', 'refused the second time', done2.status, `first ${done1.status}, second ${done2.status}`, done2.status >= 400)

  const bill1 = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [], sessionId, idempotencyKey: 'adv-session-bill' })
  const bill2 = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [], sessionId, idempotencyKey: 'adv-session-bill-2' })
  record('invoicing one session twice under two different idempotency keys', 'refused (a session is invoiced once)', bill2.status, `first ${bill1.status} (${bill1.body?.total}), second ${bill2.status} ${JSON.stringify(bill2.body)?.slice(0, 140)}`, bill2.status >= 400, 'Critical')

  const pauseClosed = await call('S', 'post', `/api/sessions/${sessionId}/pause`)
  record('pausing a session that already ended', 'refused', pauseClosed.status, JSON.stringify(pauseClosed.body)?.slice(0, 140) ?? '', pauseClosed.status >= 400)

  const cancelBilled = await call('S', 'post', `/api/sessions/${sessionId}/cancel`, { endShiftId: shiftId, reason: 'ChangedMind', details: null })
  record('cancelling a session that was already invoiced', 'refused', cancelBilled.status, JSON.stringify(cancelBilled.body)?.slice(0, 140) ?? '', cancelBilled.status >= 400, 'Critical')

  // time running backwards during a live session
  const s3 = await call('S', 'post', '/api/sessions', { shiftId, deviceId: devices[1]?.id ?? dev.id, playType: 'Single' })
  const s3id = s3.body?.sessionId
  await setClock(now - 10 * 60_000)
  await setClock(now + 5 * 60_000)
  const done3 = await call('S', 'post', `/api/sessions/${s3id}/complete`, { endShiftId: shiftId })
  const bill3 = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [], sessionId: s3id, idempotencyKey: 'adv-clock' })
  record('the clock moved backwards while a session ran', 'no negative or absurd charge', bill3.status, `complete ${done3.status}, invoice ${bill3.status}, total ${bill3.body?.total}`, bill3.status < 300 && typeof bill3.body?.total === 'number' && bill3.body.total >= 0)

  // ---------- 4. refunds
  const target = first.body?.id
  const rf1 = await call('A', 'post', `/api/sales/${target}/refund`, { reason: 'استرجاع 1', returnToStock: true })
  const rf2 = await call('A', 'post', `/api/sales/${target}/refund`, { reason: 'استرجاع 2', returnToStock: true })
  record('refunding the same invoice twice', 'refused the second time', rf2.status, `first ${rf1.status}, second ${rf2.status} ${JSON.stringify(rf2.body)?.slice(0, 140)}`, rf2.status >= 400, 'Critical')

  const rfStock = await stockOf(cheap)
  record('a refund that returns goods to stock must add them back once', `stock 8 (10 - 2 sold, +2 back)`, 200, `stock ${rfStock}`, rfStock === 8)

  const rfOwnLater = await call('S', 'post', `/api/sales/${bill1.body?.id}/refund`, { reason: 'استرجاع نقدي', returnToStock: false })
  record('a cashier refunding a gaming invoice (products only for cashiers)', 'refused', rfOwnLater.status, JSON.stringify(rfOwnLater.body)?.slice(0, 160) ?? '', rfOwnLater.status >= 400)

  // ---------- 5. permissions (backend, not the buttons)
  // A cashier may create a product (the intake screen lets a delivery bring a new item), but it must stay unsellable
  // until an Admin prices it. That is the intended split, so it is checked as a workflow rule rather than an attack.
  const staffCreatesProduct = await call('S', 'post', '/api/products', { name: 'منتج من الموظف', category: 'اختبار', unit: 'قطعة', salePrice: 10, minStock: 0, trackStock: true })
  const unpricedSale = staffCreatesProduct.status < 300
    ? await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: staffCreatesProduct.body.id, quantity: 1 }], idempotencyKey: 'adv-unpriced' })
    : { status: 0, body: null }
  record('a product created by a cashier stays unsellable until an Admin prices it', 'created, then refused at the till', unpricedSale.status, `create ${staffCreatesProduct.status}, sell ${unpricedSale.status} ${JSON.stringify(unpricedSale.body)?.slice(0, 140)}`, staffCreatesProduct.status < 300 && unpricedSale.status >= 400, 'High')

  const staffPrice = await call('S', 'put', `/api/products/${cheap}/price`, { price: 1, reason: 'تخفيض' })
  record('a cashier setting a product price', '403', staffPrice.status, String(staffPrice.status), staffPrice.status === 403 || staffPrice.status === 401, 'Critical')

  const staffRates = await call('S', 'put', `/api/devices/${dev.id}/rates`, { rates: [{ playType: 'Single', hourlyRate: 1 }] })
  record('a cashier changing device prices', '403', staffRates.status, String(staffRates.status), staffRates.status === 403 || staffRates.status === 401, 'Critical')

  const staffUsers = await call('S', 'get', '/api/users?pageSize=50')
  record('a cashier listing user accounts', '403', staffUsers.status, String(staffUsers.status), staffUsers.status === 403 || staffUsers.status === 401, 'High')

  const staffApproveReceipt = await call('S', 'post', `/api/stock-receipts/${receiptId}/approve`)
  record('a cashier approving their own stock receipt', '403', staffApproveReceipt.status, String(staffApproveReceipt.status), staffApproveReceipt.status === 403 || staffApproveReceipt.status === 401, 'Critical')

  const staffAudit = await call('S', 'get', '/api/audit-logs?pageSize=10')
  record('a cashier reading the audit log', '403', staffAudit.status, String(staffAudit.status), staffAudit.status === 403 || staffAudit.status === 401, 'High')

  const staffProfit = await call('S', 'get', `/api/reports/profit?from=${encodeURIComponent(new Date(now - 86_400_000).toISOString())}&to=${encodeURIComponent(new Date(now + 86_400_000).toISOString())}`)
  record('a cashier reading the profit report', '403', staffProfit.status, String(staffProfit.status), staffProfit.status === 403 || staffProfit.status === 401, 'High')

  const noToken = await call('NONE', 'get', '/api/sales')
  record('an unauthenticated read of the sales list', '401', noToken.status, String(noToken.status), noToken.status === 401)

  const tampered = await call('NONE', 'get', '/api/sales', undefined, A.slice(0, -4) + 'AAAA')
  record('a token with a broken signature', '401', tampered.status, String(tampered.status), tampered.status === 401)

  const otherShift = await call('A', 'post', `/api/business-days/${businessDayId}/shifts`, { staffUserId: (await call('A', 'get', '/api/users?pageSize=50')).body.items.find((u: any) => u.userName === 'e2e_staff').id, openingCash: 100 })
  record('opening a second shift for the same person in one business day', 'refused', otherShift.status, JSON.stringify(otherShift.body)?.slice(0, 140) ?? '', otherShift.status >= 400)

  // ---------- 6. concurrency (two requests in flight at once, real SQL Server)
  const lastUnit = await mk('آخر قطعة', 11, 0)
  const r2c = await call('S', 'post', '/api/stock-receipts', { shiftId, supplierName: 'مورد', invoiceReference: 'ADV-2', idempotencyKey: 'adv-receipt-2', items: [{ productId: lastUnit, quantity: 1, unitCost: 5 }] })
  await call('A', 'post', `/api/stock-receipts/${r2c.body.id}/approve`)
  const [a1, a2] = await Promise.all([
    call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: lastUnit, quantity: 1 }], idempotencyKey: 'adv-race-1' }),
    call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: lastUnit, quantity: 1 }], idempotencyKey: 'adv-race-2' }),
  ])
  const successes = [a1, a2].filter((r) => r.status < 300).length
  record('two cashiers selling the last unit at the same moment', 'exactly one succeeds', successes === 1 ? 200 : 400, `${a1.status}/${a2.status}, successes ${successes}`, successes === 1, 'Critical')

  const stockLast = await stockOf(lastUnit)
  record('the last unit cannot go below zero after the race', 'stock 0', 200, `stock ${stockLast}`, stockLast === 0, 'Critical')

  const s4 = await call('S', 'post', '/api/sessions', { shiftId, deviceId: devices[2]?.id ?? dev.id, playType: 'Single' })
  const s4id = s4.body?.sessionId
  await setClock(now + 20 * 60_000)
  const [c1, c2] = await Promise.all([
    call('S', 'post', `/api/sessions/${s4id}/complete`, { endShiftId: shiftId }),
    call('S', 'post', `/api/sessions/${s4id}/complete`, { endShiftId: shiftId }),
  ])
  const completes = [c1, c2].filter((r) => r.status < 300).length
  record('two simultaneous completes of one session', 'exactly one succeeds', completes === 1 ? 200 : 400, `${c1.status}/${c2.status}`, completes === 1, 'Critical')

  const [f1, f2] = await Promise.all([
    call('A', 'post', `/api/sales/${bill1.body?.id}/refund`, { reason: 'متزامن 1', returnToStock: false }),
    call('A', 'post', `/api/sales/${bill1.body?.id}/refund`, { reason: 'متزامن 2', returnToStock: false }),
  ])
  const refunds = [f1, f2].filter((r) => r.status < 300).length
  record('two simultaneous refunds of one invoice', 'exactly one succeeds', refunds === 1 ? 200 : 400, `${f1.status}/${f2.status}`, refunds === 1, 'Critical')

  // ---------- 7. closing with work still open
  const s5 = await call('S', 'post', '/api/sessions', { shiftId, deviceId: devices[0].id, playType: 'Single' })
  const s5id = s5.body?.sessionId
  const closeWithRunning = await call('S', 'post', `/api/business-days/${businessDayId}/shifts/${shiftId}/close`, { actualCash: 1000 })
  record('closing a shift with a session still running', 'refused', closeWithRunning.status, JSON.stringify(closeWithRunning.body)?.slice(0, 200) ?? '', closeWithRunning.status >= 400, 'Critical')

  await setClock(now + 15 * 60_000)
  await call('S', 'post', `/api/sessions/${s5id}/complete`, { endShiftId: shiftId })
  const closeUnbilled = await call('S', 'post', `/api/business-days/${businessDayId}/shifts/${shiftId}/close`, { actualCash: 1000 })
  record('closing a shift with a completed session that has no invoice', 'refused', closeUnbilled.status, JSON.stringify(closeUnbilled.body)?.slice(0, 200) ?? '', closeUnbilled.status >= 400, 'Critical')

  const bill5 = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [], sessionId: s5id, idempotencyKey: 'adv-session-5' })
  const closed = await call('S', 'post', `/api/business-days/${businessDayId}/shifts/${shiftId}/close`, { actualCash: 1000 })
  record('closing the shift once nothing is pending', 'accepted', closed.status, JSON.stringify(closed.body)?.slice(0, 160) ?? '', closed.status < 300)

  const saleOnClosed = await call('S', 'post', '/api/sales/checkout', { shiftId, items: [{ productId: cheap, quantity: 1 }], idempotencyKey: 'adv-closed-shift' })
  record('selling on a shift that is already closed', 'refused', saleOnClosed.status, JSON.stringify(saleOnClosed.body)?.slice(0, 160) ?? '', saleOnClosed.status >= 400, 'Critical')

  const sessionOnClosed = await call('S', 'post', '/api/sessions', { shiftId, deviceId: devices[0].id, playType: 'Single' })
  record('starting a session on a closed shift', 'refused', sessionOnClosed.status, JSON.stringify(sessionOnClosed.body)?.slice(0, 160) ?? '', sessionOnClosed.status >= 400, 'Critical')

  const closeAgain = await call('S', 'post', `/api/business-days/${businessDayId}/shifts/${shiftId}/close`, { actualCash: 1000 })
  record('closing the same shift twice', 'refused', closeAgain.status, JSON.stringify(closeAgain.body)?.slice(0, 160) ?? '', closeAgain.status >= 400)

  const bogusClose = await call('A', 'post', `/api/business-days/${businessDayId}/shifts/00000000-0000-0000-0000-000000000001/close`, { actualCash: 1000 })
  record('closing a shift that does not exist', '404 or 400', bogusClose.status, String(bogusClose.status), bogusClose.status === 404 || bogusClose.status === 400)

  // ---------- 8. revoked token
  const before = await call('S', 'post', '/api/auth/logout')
  const afterLogout = await call('S', 'get', '/api/sales')
  record('using the access token after signing out', 'the old token stops working at once', afterLogout.status, `logout ${before.status}, reuse ${afterLogout.status}`, afterLogout.status === 401, 'High')
  S = await login('e2e_staff', pw)

  // ---------- 9. history stays frozen
  const dashBefore = (await call('A', 'get', `/api/reports/dashboard?from=${encodeURIComponent(new Date(now - 86_400_000).toISOString())}&to=${encodeURIComponent(new Date(now + 86_400_000).toISOString())}`)).body
  await call('A', 'put', `/api/products/${cheap}/price`, { price: 99, reason: 'test' })
  const dashAfter = (await call('A', 'get', `/api/reports/dashboard?from=${encodeURIComponent(new Date(now - 86_400_000).toISOString())}&to=${encodeURIComponent(new Date(now + 86_400_000).toISOString())}`)).body
  record('raising a product price must not change what past invoices reported', 'revenue unchanged', 200, `before ${dashBefore?.grossRevenue}, after ${dashAfter?.grossRevenue}`, dashBefore?.grossRevenue === dashAfter?.grossRevenue, 'Critical')

  // ---------- 10. inventory below zero
  const negAdjust = await call('A', 'post', `/api/products/${cheap}/movements`, { type: 'ManualAdjustment', quantity: -999, unitCost: null, shiftId, reason: 'محاولة إفراغ المخزون' })
  const stockNeg = await stockOf(cheap)
  record('an adjustment that would take stock below zero', 'refused, stock never negative', negAdjust.status, `status ${negAdjust.status}, stock ${stockNeg}`, negAdjust.status >= 400 && stockNeg >= 0, 'Critical')

  const protectCount = outcomes.filter((o) => o.protected).length
  const holes = outcomes.filter((o) => !o.protected)
  const report = {
    phase: 2,
    attacks: outcomes.length,
    protectedCount: protectCount,
    holesCount: holes.length,
    outcomes,
    unexecuted: [
      'application crash / process kill during an active session or a payment',
      'database connection loss and failed transaction recovery',
      'restart during an open shift (single-process harness; state is in the database, a restart rehearsal needs the real desktop app)',
      'an expired access token (would need a 10+ minute wait; only a revoked and a tampered token were tested)',
      'a second physical machine on the same database',
      'OS clock changes outside the guarded test clock',
    ],
    notes,
  }
  fs.mkdirSync('audit-results', { recursive: true })
  fs.writeFileSync('audit-results/phase2-adversarial.json', JSON.stringify(report, null, 2))
  const md = [
    '# Phase 2 — adversarial and failure simulation', '',
    `Attacks ${outcomes.length}: protected ${protectCount}, holes ${holes.length}.`, '',
    '| id | attack | expected | status | actual | protected |', '|---|---|---|---|---|---|',
    ...outcomes.map((o) => `| ${o.id} | ${o.attack} | ${o.expected} | ${o.status} | ${String(o.actual).replace(/\|/g, '/')} | ${o.protected ? 'yes' : '**NO**'} |`),
    '', '## Holes', ...(holes.length ? holes.map((h) => `- ${h.id} [${h.severity}] ${h.attack}: ${h.actual}`) : ['none']),
    '', '## Not executed (needs an environment this harness does not have)', ...report.unexecuted.map((u) => `- ${u}`),
  ]
  fs.writeFileSync('audit-results/phase2-adversarial.md', md.join('\n'))
  console.log('AUDIT PHASE2 REPORT\n' + md.join('\n'))
})
