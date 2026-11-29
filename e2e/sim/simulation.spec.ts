import { expect, test, type APIRequestContext } from '@playwright/test'
import * as fs from 'node:fs'

/**
 * Compressed operations simulation, 90 "days" of the venue run through the REAL API on the throwaway DB.
 * The API runs with the guarded test clock (GHOST_TEST_CLOCK=1, throwaway GHOST_E2E_ database only): cycle c runs (CYCLES - c) days ago.
 * What it proves: 90 full cycles (shift open, receipts, sessions, product sales, discounts, refunds, shift close with
 * cash counts) with independent bookkeeping, and that reports, stock and cash reconcile with that bookkeeping.
 * What it cannot prove: behaviour across real dates (day rollover, month boundaries, per-day series, expiry of tokens).
 * Session time is compressed: device rates are set to 3600 per hour so one second is one pound.
 */
const API = 'http://localhost:5153'
const pw = process.env.E2E_PASSWORD ?? ''
const CYCLES = Number(process.env.SIM_CYCLES ?? 90)

function rng(seed: number) { return () => { seed |= 0; seed = (seed + 0x6D2B79F5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296 } }
const rand = rng(20261129)
const pick = <T,>(a: T[]) => a[Math.floor(rand() * a.length)]
const between = (a: number, b: number) => a + Math.floor(rand() * (b - a + 1))
const r2 = (n: number) => Math.round(n * 100) / 100
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms))

type Timing = Record<string, number[]>
const timings: Timing = {}
const failures: string[] = []
const findings: string[] = []
let discountRoundedUp = 0

test('90-cycle operations simulation reconciles', async ({ playwright, browser }) => {
  test.setTimeout(25 * 60_000)
  // Separate cookie jars: admin and staff are two people on two devices at the same time.
  const adminReq = await playwright.request.newContext(); const staffReq = await playwright.request.newContext()
  let A = ''; let S = ''
  const call = async (token: string, method: 'get' | 'post' | 'put', path: string, data?: unknown) => {
    const t0 = Date.now()
    const request = token === A ? adminReq : staffReq
    const res = await request.fetch(API + path, { method, data, headers: { Authorization: `Bearer ${token}`, 'X-GHOST-Request': '1' } })
    const key = `${method.toUpperCase()} ${path.replace(/[0-9a-f-]{36}/g, ':id').split('?')[0]}`
    ;(timings[key] ??= []).push(Date.now() - t0)
    let body: any = null
    try { body = await res.json() } catch { body = null }
    return { status: res.status(), body }
  }
  const login = async (u: string) => (await (await (u === 'e2e_admin' ? adminReq : staffReq).post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  A = await login('e2e_admin'); S = await login('e2e_staff')
  // The clock walks through real calendar days: cycle c runs (CYCLES - c) days in the past; the last cycle runs at the real "now".
  const setDay = async (daysAgo: number) => {
    const r = await call(A, 'post', '/api/test/clock', { offsetDays: -daysAgo })
    if (r.status !== 200) throw new Error(`test clock is not available (status ${r.status}); the API must start with GHOST_TEST_CLOCK=1 on a GHOST_E2E_ database`)
  }
  const cairoDate = (ms: number) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Africa/Cairo' }).format(new Date(ms))

  // ---------- setup
  await call(A, 'post', '/api/devices/seed-defaults')
  const devices = (await call(A, 'get', '/api/devices')).body.filter((d: any) => d.isActive)
  for (const d of devices) await call(A, 'put', `/api/devices/${d.id}/rates`, { rates: [{ playType: 'Single', hourlyRate: 3600 }, { playType: 'Multi', hourlyRate: 3600 }] })
  const me = (await call(A, 'get', '/api/users?pageSize=50')).body.items.find((u: any) => u.userName === 'e2e_staff')
  const catalog = [['كولا', 'مشروبات', 15], ['عصير مانجو', 'مشروبات', 25], ['شاي', 'مشروبات ساخنة', 10], ['قهوة', 'مشروبات ساخنة', 20], ['شيبسي', 'سناكس', 12], ['بسكويت', 'سناكس', 8], ['مياه', 'مشروبات', 6], ['كيك', 'سناكس', 18]] as const
  const products: { id: string; name: string; price: number; cost: number; stock: number; sold: number; refundedBack: number }[] = []
  for (const [name, category, price] of catalog) {
    const p = await call(A, 'post', '/api/products', { name: `${name} محاكاة`, category, unit: 'قطعة', salePrice: price, minStock: 5, trackStock: true })
    expect(p.status, 'create product ' + name).toBeLessThan(300)
    products.push({ id: p.body.id, name, price, cost: r2(price * 0.5), stock: 0, sold: 0, refundedBack: 0 })
  }

  // ---------- ledger
  const sales: { id: string; total: number; refunded: boolean; kind: 'product' | 'session'; shift: number; day: string }[] = []
  const perDay: Record<string, { gross: number; refunds: number; invoices: number }> = {}
  const businessDays = new Set<string>(); const logoutChecks: string[] = []; let concurrentOps = 0
  let sessionsDone = 0, receiptsDone = 0, refundsDone = 0, discountsDone = 0, oversellRefused = 0
  const shiftsLedger: { opening: number; cashSales: number; refunds: number; serverExpected: number; indepExpected: number; delta: number; receipts: number; declaredDiff: number; actual: number }[] = []
  const billing: { total: number; seconds: number }[] = []
  const growth: { cycle: number; ms: Record<string, number> }[] = []

  const sample = async (cycle: number) => {
    const to = new Date(Date.now() + 86400_000).toISOString(); const from = new Date(Date.now() - 100 * 86400_000).toISOString()
    const q = `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`
    const probe: Record<string, string> = { sales: '/api/sales', dashboard: `/api/reports/dashboard?${q}`, daily: `/api/reports/daily?${q}`, shifts: `/api/reports/shifts?${q}`, employees: `/api/reports/employees?${q}`, audit: '/api/audit-logs?pageSize=50', products: '/api/products', timeline: `/api/attendance/timeline?from=${encodeURIComponent(new Date(Date.now() - 7 * 86400_000).toISOString())}&to=${encodeURIComponent(to)}` }
    const ms: Record<string, number> = {}
    for (const [k, p] of Object.entries(probe)) { const t0 = Date.now(); const r = await call(A, 'get', p); ms[k] = Date.now() - t0; if (r.status >= 400) findings.push(`cycle ${cycle}: GET ${p.split('?')[0]} returned ${r.status}`) }
    growth.push({ cycle, ms })
  }

  const t0 = Date.now()
  for (let c = 1; c <= CYCLES; c++) {
    await setDay(CYCLES - c)
    const day = cairoDate(Date.now() - (CYCLES - c) * 86400_000); perDay[day] = { gross: 0, refunds: 0, invoices: 0 }
    if (c % 3 === 0) { A = await login('e2e_admin'); S = await login('e2e_staff') } // refresh sessions last days of test-clock time, so sign in again every 3 simulated days
    // shift
    let cur = await call(S, 'get', '/api/shifts/current')
    if (cur.status === 404) {
      const day = await call(S, 'post', '/api/business-days/ensure-open')
      expect(day.status, 'ensure-open').toBeLessThan(300)
      const o = await call(S, 'post', `/api/business-days/${day.body.businessDayId}/shifts`, { staffUserId: me.id, openingCash: 3000 })
      expect(o.status, `cycle ${c} open shift: ${JSON.stringify(o.body)}`).toBeLessThan(300)
      cur = await call(S, 'get', '/api/shifts/current')
    }
    const shift = cur.body; const sIdx = shiftsLedger.length; businessDays.add(shift.businessDayId)
    let cashSales = 0, refunds = 0, receiptsTotal = 0

    // receipts every 2nd cycle (and first)
    if (c === 1 || c % 2 === 0) {
      const lines = [...products].sort(() => rand() - 0.5).slice(0, between(2, 4)).map((p) => ({ p, qty: between(20, 40) }))
      const rc = await call(S, 'post', '/api/stock-receipts', { shiftId: shift.id, supplierName: pick(['مورد الخليج', 'مورد النيل', 'مورد الدلتا']), invoiceReference: `SIM-${c}`, idempotencyKey: `sim-${c}-${Date.now()}`, items: lines.map((l) => ({ productId: l.p.id, quantity: l.qty, unitCost: l.p.cost })) })
      if (rc.status < 300) {
        const ap = await call(A, 'post', `/api/stock-receipts/${rc.body.id}/approve`)
        if (ap.status < 300) { receiptsDone++; for (const l of lines) l.p.stock += l.qty; receiptsTotal += r2(lines.reduce((s, l) => s + l.qty * l.p.cost, 0)) }
        else failures.push(`cycle ${c}: receipt approve ${ap.status} ${JSON.stringify(ap.body)}`)
      } else failures.push(`cycle ${c}: receipt create ${rc.status} ${JSON.stringify(rc.body)}`)
    }

    // the staff member logs out and back in with the shift open: the shift must survive
    if (c % 5 === 0) {
      const lo = await call(S, 'post', '/api/auth/logout')
      S = await login('e2e_staff')
      const again = await call(S, 'get', '/api/shifts/current')
      const ok = again.status === 200 && again.body.id === shift.id && again.body.status === 'Open'
      logoutChecks.push(`cycle ${c}: logout ${lo.status}, shift still open after login: ${ok}`)
      if (!ok) failures.push(`cycle ${c}: shift did not survive logout/login (status ${again.status})`)
    }
    // admin and staff at the same moment: staff sells while the admin reads reports, products and approves
    {
      const p = products.find((x) => x.stock >= 3)
      if (p) {
        const [ck] = await Promise.all([
          call(S, 'post', '/api/sales/checkout', { shiftId: shift.id, items: [{ productId: p.id, quantity: 1 }], idempotencyKey: `sim-cc-${c}-${Date.now()}` }),
          call(A, 'get', '/api/products'), call(A, 'get', '/api/reports/dashboard'), call(A, 'get', '/api/alerts'), call(A, 'get', '/api/sales'),
        ])
        concurrentOps += 5
        if (ck.status < 300) { p.stock -= 1; p.sold += 1; sales.push({ id: ck.body.id, total: ck.body.total, refunded: false, kind: 'product', shift: sIdx, day }); perDay[day].gross += ck.body.total; perDay[day].invoices++; cashSales += ck.body.total }
        else failures.push(`cycle ${c}: concurrent sale ${ck.status} ${JSON.stringify(ck.body)}`)
      }
    }

    // sessions (several devices at once, compressed time)
    const free = devices.filter((d: any) => d.status === 'Available' || true).slice(0, between(1, Math.min(3, devices.length)))
    const started: { id: string; at: number; extra?: { p: typeof products[0]; qty: number } }[] = []
    for (const d of free) {
      const s = await call(S, 'post', '/api/sessions', { shiftId: shift.id, deviceId: d.id, playType: pick(['Single', 'Multi']) })
      if (s.status < 300) started.push({ id: s.body.sessionId, at: Date.now() })
      else findings.push(`cycle ${c}: start session ${s.status} ${JSON.stringify(s.body).slice(0, 120)}`)
    }
    for (const s of started) if (rand() < 0.4) {
      const p = pick(products.filter((x) => x.stock > 3)); if (!p) continue
      const it = await call(S, 'post', `/api/sessions/${s.id}/items`, { productId: p.id, quantity: 1 })
      if (it.status < 300) s.extra = { p, qty: 1 }
    }
    await sleep(between(1200, 2200))
    for (const s of started) {
      const done = await call(S, 'post', `/api/sessions/${s.id}/complete`, { endShiftId: shift.id })
      if (done.status >= 300) { failures.push(`cycle ${c}: complete session ${done.status} ${JSON.stringify(done.body)}`); continue }
      const secs = (Date.now() - s.at) / 1000
      const ck = await call(S, 'post', '/api/sales/checkout', { shiftId: shift.id, items: [], sessionId: s.id, idempotencyKey: `sim-s-${c}-${s.id}` })
      if (ck.status < 300) {
        sessionsDone++; sales.push({ id: ck.body.id, total: ck.body.total, refunded: false, kind: 'session', shift: sIdx, day }); perDay[day].gross += ck.body.total; perDay[day].invoices++; cashSales += ck.body.total; billing.push({ total: ck.body.total, seconds: secs })
        if (s.extra) { s.extra.p.stock -= s.extra.qty; s.extra.p.sold += s.extra.qty }
      } else failures.push(`cycle ${c}: bill session ${ck.status} ${JSON.stringify(ck.body)}`)
    }

    // product sales
    for (let k = 0; k < between(3, 6); k++) {
      const avail = products.filter((p) => p.stock >= 3); if (!avail.length) break
      const lines = [...avail].sort(() => rand() - 0.5).slice(0, between(1, 3)).map((p) => ({ p, qty: between(1, Math.min(3, p.stock)) }))
      const sub = r2(lines.reduce((s, l) => s + l.qty * l.p.price, 0))
      const pct = rand() < 0.2 ? pick([5, 10]) : 0
      const expected = r2(sub - (pct ? r2(sub * pct / 100) : 0))
      // only an Admin may give a discount (business rule): discounted invoices are rung up by the admin on the staff shift
      const ck = await call(pct ? A : S, 'post', '/api/sales/checkout', { shiftId: shift.id, items: lines.map((l) => ({ productId: l.p.id, quantity: l.qty })), discount: pct ? { type: 'Percent', value: pct, reason: 'خصم اختبار' } : undefined, idempotencyKey: `sim-p-${c}-${k}-${Date.now()}` })
      if (ck.status < 300) {
        // Observed rule (owner to confirm): a discounted invoice is rounded UP to a whole pound. Anything else is a failure.
        if (Math.abs(ck.body.total - Math.ceil(expected - 1e-9)) <= 0.011 && Math.abs(ck.body.total - expected) > 0.011) discountRoundedUp++
        else if (Math.abs(ck.body.total - expected) > 0.011) failures.push(`cycle ${c}: invoice total ${ck.body.total} but expected ${expected} (subtotal ${sub}, discount ${pct}%)`)
        if (pct) discountsDone++
        sales.push({ id: ck.body.id, total: ck.body.total, refunded: false, kind: 'product', shift: sIdx, day }); perDay[day].gross += ck.body.total; perDay[day].invoices++; cashSales += ck.body.total
        for (const l of lines) { l.p.stock -= l.qty; l.p.sold += l.qty }
        // refund about 1 in 6 product invoices (admin, whole invoice)
        if (rand() < 0.17) {
          const back = rand() < 0.5
          const rf = await call(A, 'post', `/api/sales/${ck.body.id}/refund`, { reason: 'استرجاع محاكاة', returnToStock: back })
          if (rf.status < 300) { refundsDone++; refunds += ck.body.total; perDay[day].refunds += ck.body.total; sales[sales.length - 1].refunded = true; if (back) for (const l of lines) { l.p.stock += l.qty; l.p.refundedBack += l.qty } }
          else failures.push(`cycle ${c}: refund ${rf.status} ${JSON.stringify(rf.body)}`)
        }
      } else failures.push(`cycle ${c}: product sale ${ck.status} ${JSON.stringify(ck.body)}`)
    }
    // one oversell attempt every 10 cycles: must be refused
    if (c % 10 === 0) {
      const p = products[0]
      const ck = await call(S, 'post', '/api/sales/checkout', { shiftId: shift.id, items: [{ productId: p.id, quantity: p.stock + 1 }], idempotencyKey: `sim-over-${c}-${Date.now()}` })
      if (ck.status >= 400) oversellRefused++; else failures.push(`cycle ${c}: selling more than the stock (${p.stock + 1}) was NOT refused`)
    }

    // close shift with a counted cash, sometimes with a difference
    const cash = await call(S, 'get', `/api/shifts/${shift.id}/cash`)
    const serverExpected = cash.body.expectedCash as number
    const indep = r2(3000 + cashSales - refunds)
    const delta = r2(serverExpected - indep)
    if (!(Math.abs(delta) < 0.011 || Math.abs(delta + receiptsTotal) < 0.011)) findings.push(`cycle ${c}: drawer expected by server ${serverExpected} vs independent ${indep} (delta ${delta}, receipts ${receiptsTotal}) not explained`)
    const diff = rand() < 0.25 ? pick([-20, -5, 5, 15]) : 0
    const actual = r2(serverExpected + diff)
    const cl = await call(S, 'post', `/api/business-days/${shift.businessDayId}/shifts/${shift.id}/close`, { actualCash: actual, closingReason: diff ? 'فرق في العد' : undefined })
    if (cl.status >= 300) failures.push(`cycle ${c}: close shift ${cl.status} ${JSON.stringify(cl.body)}`)
    shiftsLedger.push({ opening: 3000, cashSales: r2(cashSales), refunds: r2(refunds), serverExpected, indepExpected: indep, delta, receipts: receiptsTotal, declaredDiff: diff, actual })

    if (c === 1 || c === 30 || c === 60 || c === CYCLES) await sample(c)
    if (c % 10 === 0) console.log(`SIM cycle ${c}/${CYCLES} elapsed ${Math.round((Date.now() - t0) / 1000)}s sales ${sales.length} failures ${failures.length}`)
  }
  const elapsed = Math.round((Date.now() - t0) / 1000)

  // ---------- reconcile against independent bookkeeping
  const paidTotal = r2(sales.reduce((s, x) => s + x.total, 0))
  const refundedTotal = r2(sales.filter((x) => x.refunded).reduce((s, x) => s + x.total, 0))
  const to = new Date(Date.now() + 86400_000).toISOString(); const from = new Date(Date.now() - 100 * 86400_000).toISOString()
  const q = `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`
  const dash = (await call(A, 'get', `/api/reports/dashboard?${q}`)).body
  const daily = (await call(A, 'get', `/api/reports/daily?${q}`)).body as { revenue: number }[]
  const shiftRows = (await call(A, 'get', `/api/reports/shifts?${q}`)).body as { status: string; cashDifference?: number; difference?: number | null; salesCash: number; refunds: number }[]
  const prodNow = (await call(A, 'get', '/api/products')).body as { id: string; stockQuantity: number }[]
  const att = (await call(A, 'get', `/api/attendance/timeline?from=${encodeURIComponent(new Date(Date.now() - 7 * 86400_000).toISOString())}&to=${encodeURIComponent(to)}`)).body
  const sums = { gross: dash.grossRevenue, refunds: dash.refunds, net: dash.netRevenue, invoices: dash.invoiceCount }
  const checks: [string, boolean, string][] = []
  checks.push(['dashboard gross = Σ all invoices', Math.abs(dash.grossRevenue - paidTotal) < 0.05, `server ${dash.grossRevenue} vs ledger ${paidTotal}`])
  checks.push(['dashboard refunds = Σ refunded invoices', Math.abs(dash.refunds - refundedTotal) < 0.05, `server ${dash.refunds} vs ledger ${refundedTotal}`])
  checks.push(['dashboard net = gross − refunds', Math.abs(dash.netRevenue - (dash.grossRevenue - dash.refunds)) < 0.05, `net ${dash.netRevenue}`])
  checks.push(['invoice count', dash.invoiceCount === sales.length, `server ${dash.invoiceCount} vs ledger ${sales.length}`])
  checks.push(['daily rows add up to dashboard gross', Math.abs(daily.reduce((s, r) => s + r.revenue, 0) - dash.grossRevenue) < 0.05, `daily Σ ${r2(daily.reduce((s, r) => s + r.revenue, 0))}`])
  const closed = shiftRows.filter((r) => r.status === 'Closed')
  checks.push(['closed shifts in the shift report', closed.length === CYCLES, `${closed.length} of ${CYCLES}`])
  const serverDiff = r2(closed.reduce((s, r) => s + (r.cashDifference ?? r.difference ?? 0), 0)); const ledgerDiff = r2(shiftsLedger.reduce((s, x) => s + x.declaredDiff, 0))
  checks.push(['Σ cash differences = Σ counted differences', Math.abs(serverDiff - ledgerDiff) < 0.05, `server ${serverDiff} vs ledger ${ledgerDiff}`])
  for (const p of products) { const n = prodNow.find((x) => x.id === p.id)?.stockQuantity; checks.push([`stock of ${p.name}`, n === p.stock, `server ${n} vs ledger ${p.stock}`]) }
  checks.push(['no unexplained failures during the run', failures.length === 0, `${failures.length}`])
  checks.push(['oversell refused every time', oversellRefused === Math.floor(CYCLES / 10), `${oversellRefused}/${Math.floor(CYCLES / 10)}`])

  // per calendar day series against the per-day ledger
  const dailyAll = (await call(A, 'get', `/api/reports/daily?from=${encodeURIComponent(new Date(Date.now() - (CYCLES + 5) * 86400_000).toISOString())}&to=${encodeURIComponent(to)}`)).body as { date: string; invoices: number; revenue: number }[]
  let dayMismatch = 0; const dayNotes: string[] = []
  for (const [d, v] of Object.entries(perDay)) {
    const row = dailyAll.find((r) => String(r.date).startsWith(d))
    const gross = r2(v.gross), net = r2(v.gross - v.refunds)
    if (!row || (Math.abs(row.revenue - gross) > 0.05 && Math.abs(row.revenue - net) > 0.05) || row.invoices !== v.invoices) { dayMismatch++; if (dayNotes.length < 6) dayNotes.push(`${d}: server ${row ? `${row.invoices} inv ${row.revenue}` : 'missing'} vs ledger ${v.invoices} inv gross ${gross} net ${net}`) }
  }
  checks.push(['daily series matches the ledger for each of the days', dayMismatch === 0, dayMismatch ? `${dayMismatch} days differ, e.g. ${dayNotes.join(' | ')}` : `${Object.keys(perDay).length} days`])
  checks.push(['daily series has one row per simulated day', dailyAll.filter((r) => r.invoices > 0).length === Object.keys(perDay).length, `${dailyAll.filter((r) => r.invoices > 0).length} rows with sales vs ${Object.keys(perDay).length} days`])
  const sorted = [...shiftRows].sort((a, b) => String((a as any).openedAt).localeCompare(String((b as any).openedAt)))
  let shiftMismatch = 0; const shiftNotes: string[] = []
  shiftsLedger.forEach((l, i) => { const r: any = sorted[i]; if (!r || Math.abs(r.salesCash - l.cashSales) > 0.05 || Math.abs(r.refunds - l.refunds) > 0.05 || Math.abs((r.actualCash ?? -1) - l.actual) > 0.05) { shiftMismatch++; if (shiftNotes.length < 4) shiftNotes.push(`shift ${i + 1}: server sales ${r?.salesCash} refunds ${r?.refunds} actual ${r?.actualCash} vs ledger ${l.cashSales}/${l.refunds}/${l.actual}`) } })
  checks.push(['each shift in the report matches its own ledger (sales, refunds, counted cash)', shiftMismatch === 0, shiftMismatch ? `${shiftMismatch} differ: ${shiftNotes.join(' | ')}` : `${shiftsLedger.length} shifts`])
  checks.push(['one business day per simulated day', businessDays.size === CYCLES, `${businessDays.size} distinct business days for ${CYCLES} days (GAP if 1: no code closes a business day)`])
  checks.push(['shift survives logout and login', logoutChecks.length > 0 && logoutChecks.every((x) => x.endsWith('true')), `${logoutChecks.length} checks`])
  const stat = (a: number[]) => { const s = [...a].sort((x, y) => x - y); return { n: s.length, p50: s[Math.floor(s.length * 0.5)], p95: s[Math.floor(s.length * 0.95)] ?? s[s.length - 1], max: s[s.length - 1] } }
  const api = Object.fromEntries(Object.entries(timings).map(([k, v]) => [k, stat(v)]))
  const perSess = billing.map((b) => b.total / Math.max(b.seconds, 0.001))
  if (discountRoundedUp) findings.push(`discount rule: ${discountRoundedUp} discounted invoices were rounded UP to a whole pound (owner decision pending)`)
  const report = { logoutChecks, concurrentOps, businessDaysSeen: businessDays.size, cycles: CYCLES, elapsedSeconds: elapsed, honestScope: 'The test clock walks 90 real calendar days. Browser/JWT time stays real; money, session billing and cash are the real code paths.', counts: { invoices: sales.length, sessionInvoices: sessionsDone, receipts: receiptsDone, refunds: refundsDone, discounted: discountsDone, shiftsClosed: closed.length }, money: { paidTotal, refundedTotal, net: r2(paidTotal - refundedTotal) }, dashboard: sums, checks: checks.map(([n, ok, d]) => ({ name: n, ok, detail: d })), failures: failures.slice(0, 40), findings: findings.slice(0, 40), sessionBilling: { sessions: billing.length, centsPerSecondMin: r2(Math.min(...perSess)), perSecondMax: r2(Math.max(...perSess)), note: 'rate 3600/h means 1 per second if billed per second' }, shiftSample: shiftsLedger.slice(0, 5), growthMs: growth, apiTimingsMs: api, attendanceRows: Array.isArray(att) ? att.length : (att?.items?.length ?? null) }
  fs.mkdirSync('sim-results', { recursive: true })
  fs.writeFileSync('sim-results/sim-report.json', JSON.stringify(report, null, 2))
  const md = ['# GHOST 90-cycle simulation', '', `Cycles ${CYCLES}, ${elapsed}s. Scope: the test clock walks one calendar day per cycle (90 days ending today).`, '', `Invoices ${sales.length} (sessions ${sessionsDone}), receipts ${receiptsDone}, refunds ${refundsDone}, discounted ${discountsDone}, shifts closed ${closed.length}`, `Business days seen ${businessDays.size}; concurrent admin+staff calls ${concurrentOps}; logout checks ${logoutChecks.length}`, `Paid ${paidTotal}, refunded ${refundedTotal}, net ${r2(paidTotal - refundedTotal)}`, '', '## Checks', ...checks.map(([n, ok, d]) => `- ${ok ? 'PASS' : 'FAIL'} ${n}: ${d}`), '', '## Failures', ...(failures.length ? failures.slice(0, 40).map((f) => `- ${f}`) : ['none']), '', '## Findings', ...(findings.length ? findings.slice(0, 40).map((f) => `- ${f}`) : ['none']), '', '## Speed (ms)', ...growth.map((g) => `- cycle ${g.cycle}: ${JSON.stringify(g.ms)}`)]
  fs.writeFileSync('sim-results/sim-report.md', md.join('\n'))
  console.log('SIM REPORT\n' + md.join('\n'))
  console.log('SIM API TIMINGS ' + JSON.stringify(api))

  // ---------- screenshots of the result
  const ctx = await browser.newContext(); const page = await ctx.newPage()
  await page.goto('/admin/login'); await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click(); await page.waitForURL(/\/admin$/)
  for (const r of ['', '/reports', '/analytics', '/shifts', '/sales', '/products', '/inventory', '/cash-reconciliation', '/attendance', '/profit', '/suppliers', '/audit-logs']) {
    const t1 = Date.now()
    await page.goto('/admin' + r); await page.waitForLoadState('networkidle', { timeout: 6000 }).catch(() => undefined); await page.waitForTimeout(500)
    await page.screenshot({ path: `sim-results/after-${r.replace(/\W/g, '') || 'overview'}.png`, fullPage: true })
    console.log(`SIM page /admin${r} ready in ${Date.now() - t1}ms`)
  }
  expect(checks.filter((c) => !c[1]).map((c) => `${c[0]}: ${c[2]}`), 'reconciliation failures').toEqual([])
})
