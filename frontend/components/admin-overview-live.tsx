'use client'

import { greetingText } from '@/lib/greeting'
import { parseMoney } from '@/lib/money'
import { useAdminAuth } from '@/lib/admin-auth'
import { useEffect, useMemo, useRef, useState } from 'react'
import Link from 'next/link'
import { Bar, BarChart, CartesianGrid, Legend, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Activity, AlertTriangle, Banknote, Clock, Gamepad2, PackageCheck, Receipt, TrendingUp, Wallet } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, zonedMidnight, zonedYmd, type DigitMode } from '@/lib/admin-format'
import { getDailyReport, getDashboard, getDeviceReport, collectFromTreasury, getShiftCash, getShiftReport, getTreasuryPool, newIdempotencyKey, type ApiTreasuryPool, listAlerts, listShifts, type ApiAlert, type ApiCashSummary, type ApiDailyRow, type ApiDashboard, type ApiDeviceReportRow, type ApiShift, type ApiShiftReportRow } from '@/lib/ghost-api'
import { alertHref, SEVERITY_AR, alertText } from '@/lib/alert-labels'
import { sumMoney, toMoney2 } from '@/lib/money-sum'
import { formatDayMonth, formatMonth, VENUE_TZ } from '@/lib/dates'
import styles from '@/components/admin-overview.module.css'

type Period = 'day' | 'week' | 'month'
const PERIODS: { id: Period; label: string }[] = [{ id: 'day', label: 'يومي' }, { id: 'week', label: 'أسبوعي' }, { id: 'month', label: 'شهري' }]
const addDays = (d: Date, n: number) => { const x = new Date(d); x.setDate(x.getDate() + n); return x }
const pad = (n: number) => String(n).padStart(2, '0')
const ymd = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
const parseYmd = (s: string) => { const [y, m, d] = s.slice(0, 10).split('-').map(Number); return new Date(y, m - 1, d) }
const weekStart = (d: Date) => addDays(d, -((d.getDay() + 1) % 7)) // weeks start on Saturday

/** Sum the server's daily rows into day, week or month buckets. Nothing is estimated: a bucket is the sum of its rows. */
export function bucketize(rows: ApiDailyRow[], period: Period, today: Date): { key: string; label: string; gaming: number; products: number; revenue: number; discounts: number }[] {
  const count = period === 'day' ? 14 : period === 'week' ? 12 : 12
  const keys: { key: string; label: string }[] = []
  for (let i = count - 1; i >= 0; i--) {
    if (period === 'day') { const d = addDays(today, -i); keys.push({ key: ymd(d), label: formatDayMonth(d.toISOString(), VENUE_TZ) }) }
    else if (period === 'week') { const d = addDays(weekStart(today), -7 * i); keys.push({ key: ymd(d), label: formatDayMonth(d.toISOString(), VENUE_TZ) }) }
    else { const d = new Date(today.getFullYear(), today.getMonth() - i, 1); keys.push({ key: `${d.getFullYear()}-${pad(d.getMonth() + 1)}`, label: formatMonth(`${d.getFullYear()}-${pad(d.getMonth() + 1)}`) }) }
  }
  const map = new Map(keys.map((k) => [k.key, { ...k, gaming: 0, products: 0, revenue: 0, discounts: 0 }]))
  for (const r of rows) {
    const d = parseYmd(r.date)
    const k = period === 'day' ? ymd(d) : period === 'week' ? ymd(weekStart(d)) : `${d.getFullYear()}-${pad(d.getMonth() + 1)}`
    const b = map.get(k); if (b) { b.gaming += r.gamingRevenue; b.products += r.productRevenue; b.revenue += r.revenue; b.discounts += r.discounts }
  }
  return keys.map((k) => map.get(k.key)!)
}

/** Background reads keep the last result, but never pretend a failed refresh is current. */
function useLiveLoad<T>(load: () => Promise<T>, everyMs = 60_000) {
  const loader = useRef(load)
  useEffect(() => { loader.current = load }, [load])
  const [state, setState] = useState<{ data?: T; error?: string; loading: boolean; updatedAt?: string; refreshing?: boolean }>({ loading: true })
  const [tick, setTick] = useState(0)
  useEffect(() => {
    let live = true
    let running = false
    const run = async () => {
      if (running) return
      running = true
      setState((prev) => ({ ...prev, refreshing: true }))
      try { const data = await loader.current(); if (live) setState({ data, loading: false, refreshing: false, updatedAt: new Date().toISOString() }) }
      catch (e) { if (live) setState((prev) => ({ ...prev, loading: false, refreshing: false, error: e instanceof Error ? e.message : 'تعذر التحميل.' })) }
      finally { running = false }
    }
    void run()
    const visible = () => { if (document.visibilityState === 'visible') void run() }
    const timer = setInterval(visible, everyMs)
    window.addEventListener('focus', visible)
    return () => { live = false; clearInterval(timer); window.removeEventListener('focus', visible) }
  }, [everyMs, tick])
  return { ...state, refresh: () => setTick((k) => k + 1) }
}


type Data = { dash: ApiDashboard; yesterday: ApiDashboard; daily: ApiDailyRow[]; devices: ApiDeviceReportRow[]; shifts: ApiShiftReportRow[]; open: { shift: ApiShift; cash: ApiCashSummary }[]; pool: ApiTreasuryPool; alerts: ApiAlert[] }

export function AdminOverviewLive({ token, digits, timezone }: { token: string; digits: DigitMode; timezone: string }) {
  const me = useAdminAuth().user
  const [period, setPeriod] = useState<Period>('day')
  const state = useLiveLoad<Data>(async () => {
    const z = zonedYmd(new Date(), timezone)
    const at = (dayOffset: number, monthOffset = 0) => zonedMidnight(z.y, z.m + monthOffset, monthOffset ? 1 : z.d + dayOffset, timezone)
    const t0 = at(0); const t1 = at(1); const y0 = at(-1); const m0 = at(0, -11)
    const iso = (d: Date) => d.toISOString()
    const [dash, yesterday, daily, devices, shifts, openList, alerts, pool] = await Promise.all([
      getDashboard(token, iso(t0), iso(t1)), getDashboard(token, iso(y0), iso(t0)), getDailyReport(token, iso(m0), iso(t1)),
      getDeviceReport(token, iso(at(-29)), iso(t1)), getShiftReport(token, iso(at(-29)), iso(t1)), listShifts(token, { status: 'Open', pageSize: 20 }), listAlerts(token), getTreasuryPool(token),
    ])
    const open = await Promise.all(openList.items.map(async (shift) => ({ shift, cash: await getShiftCash(token, shift.id) })))
    return { dash, yesterday, daily, devices, shifts, open, alerts, pool }
  })
  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number) => formatDigits(String(v), digits)
  const buckets = useMemo(() => (d ? bucketize(d.daily, period, (() => { const z = zonedYmd(new Date(), timezone); return new Date(z.y, z.m - 1, z.d) })()) : []), [d, period, timezone])
  // Money totals are summed in integer piasters (lib/money-sum): a bucket row can carry a fraction of a pound
  // (a gaming line rounded to piasters), and adding those floats drifts off by a piaster on the printed total.
  const gamingTotal = sumMoney(buckets.map((b) => b.gaming))
  const productsTotal = sumMoney(buckets.map((b) => b.products))
  // The period's revenue is what the venue recorded - the invoice totals, after the discount - not the two activity
  // columns added together. They differ by the discount, which is printed on the same line (15 Dec 2026).
  const periodTotal = sumMoney(buckets.map((b) => b.revenue))
  const discountsTotal = sumMoney(buckets.map((b) => b.discounts))
  const chartData = buckets.map((b) => ({ name: b.label, gaming: Math.round(b.gaming * 100) / 100, products: Math.round(b.products * 100) / 100 }))
  const hasRevenue = periodTotal > 0
  const delta = d ? d.dash.grossRevenue - d.yesterday.grossRevenue : 0
  const pct = d && d.yesterday.grossRevenue >= 50 ? Math.round((delta / d.yesterday.grossRevenue) * 100) : null
  const todayRow = d?.daily.find((r) => r.date.slice(0, 10) === (() => { const z = zonedYmd(new Date(), timezone); return `${z.y}-${pad(z.m)}-${pad(z.d)}` })())
  const drawer = d ? sumMoney(d.open.map((o) => o.cash.expectedCash)) : 0
  const diffs = d ? d.shifts.filter((s) => s.status !== 'Open' && s.difference !== null && s.difference !== 0) : []
  const devs = d ? [...d.devices].filter((x) => x.sessions > 0).sort((a, b) => b.revenue - a.revenue).slice(0, 5) : []

  return <div className={`admin-page-content ov ${styles.screen}`}>
    <PageHeader eyebrow={me ? greetingText(me) : 'أهلاً بإدارة GHOST'} title="نظرة عامة" description="ملخص اليوم ومقارنته بالأمس." />
    <div className="page-freshness" role="status"><span className={state.error ? 'is-stale' : ''}>{state.refreshing ? 'جارٍ تحديث الأرقام…' : state.updatedAt ? `آخر تحديث ${when(state.updatedAt, timezone)}` : 'جارٍ تحميل الأرقام…'}</span><button type="button" className="admin-secondary-button" disabled={state.refreshing} onClick={state.refresh}>تحديث الآن</button></div>
    <Status loading={state.loading} error={state.error} skeleton="stats" />
    {state.data && state.error && <p className="page-stale-note">الأرقام المعروضة من آخر تحميل ناجح، وليست تحديثًا جديدًا. أعد المحاولة بعد عودة الاتصال.</p>}
    {d && <>
      <div className="ov-stats">
        <Stat icon={<Wallet size={18} />} label="القابل للتحصيل الآن" value={m(d.pool.poolTotal)} note={`${d.pool.openShiftId ? 'المبلغ الموجود في الخزنة الآن' : d.pool.poolTotal > 0 ? 'من آخر شيفت اتقفل' : 'لا يوجد مبلغ للتحصيل'} · بيتوقف عند صفر لو سالب`} id="drawer" />
        <Stat icon={<Banknote size={18} />} label="إيراد اليوم" value={m(d.dash.grossRevenue)} note={`أمس ${m(d.yesterday.grossRevenue)}${pct === null ? '' : pct === 0 ? ' · لا تغيير' : ` · ${delta >= 0 ? '+' : '−'}${n(Math.abs(pct))}٪`}`} extra={todayRow ? `وقت اللعب ${m(todayRow.gamingRevenue)} · المنتجات ${m(todayRow.productRevenue)}` : undefined} href="/admin/sales" id="today" />
        <Stat icon={<Receipt size={18} />} label="فواتير اليوم" value={n(d.dash.invoiceCount)} note={`صافي ${m(d.dash.netRevenue)}`} href="/admin/sales" id="invoices" />
        <Stat icon={<Gamepad2 size={18} />} label="جلسات نشطة الآن" value={n(d.dash.activeSessions)} note={`ساعات اللعب اليوم ${n(Math.round(d.dash.gamingHours * 10) / 10)}`} href="/admin/sessions" id="sessions" />
        <Stat icon={<Clock size={18} />} label="شيفتات مفتوحة" value={n(d.open.length)} note={d.open.length ? 'مفتوحة الآن' : 'لا توجد شيفت مفتوحة'} href="/admin/shifts" id="shifts" />
      </div>

      <Collect token={token} pool={d.pool} m={m} onDone={state.refresh} />

      <section className="ui-card ui-card--padded ov-chart" aria-label="الإيراد">
        <div className="ov-chart-head">
          <div><h2>الإيراد</h2><p>إيراد الألعاب مقابل المنتجات</p></div>
          <div className="ov-seg" role="tablist" aria-label="الفترة">
            {PERIODS.map((p) => <button key={p.id} role="tab" type="button" aria-selected={period === p.id} className={period === p.id ? 'is-on' : ''} onClick={() => setPeriod(p.id)}>{p.label}</button>)}
          </div>
        </div>
        <p className="ov-chart-total" data-testid="chart-total" data-gaming={toMoney2(gamingTotal)} data-products={toMoney2(productsTotal)} data-total={toMoney2(periodTotal)}>
          إجمالي الفترة: <strong>{m(periodTotal)}</strong> · الألعاب {m(gamingTotal)} · المنتجات {m(productsTotal)}
          {discountsTotal > 0 && <> · الخصومات داخل الفترة {m(discountsTotal)}</>}
        </p>
        {hasRevenue ? <div className="ov-chart-box" dir="ltr"><ResponsiveContainer width="100%" height={190}>
          <BarChart data={chartData} margin={{ top: 8, right: 8, left: 0, bottom: 0 }}>
            <CartesianGrid vertical={false} stroke="var(--line)" />
            <XAxis dataKey="name" tickLine={false} axisLine={false} fontSize={12} tick={{ fill: "var(--muted)" }} />
            <YAxis tickLine={false} axisLine={false} fontSize={12} width={48} tick={{ fill: "var(--muted)" }} />
            <Tooltip contentStyle={{ background: "var(--card)", border: "1px solid var(--line)", borderRadius: 8 }} itemStyle={{ color: "var(--foreground)" }} labelStyle={{ color: "var(--foreground)" }} cursor={{ fill: "var(--line)", opacity: 0.35 }} formatter={(v) => m(Number(v))} />
            <Legend />
            <Bar isAnimationActive={false} dataKey="gaming" name="الألعاب" stackId="r" fill="var(--brand-green)" radius={[0, 0, 0, 0]} />
            <Bar isAnimationActive={false} dataKey="products" name="المنتجات والمبيعات" stackId="r" fill="var(--brand-gold)" radius={[4, 4, 0, 0]} />
          </BarChart></ResponsiveContainer></div> : <p className="ov-empty">لا توجد إيرادات في هذه الفترة بعد.</p>}
      </section>

      <div className="ov-grid ov-grid--calm">
        <Panel title="بانتظار مراجعتك" icon={<PackageCheck size={16} />}>
          <ul>
            <li><Link href="/admin/products" data-testid="go-pricing"><span>منتجات بانتظار التسعير</span><b>{n(d.dash.pendingPricingProducts)}</b></Link></li>
            <li><Link href="/admin/inventory" data-testid="go-low-stock"><span>منتجات منخفضة المخزون</span><b>{n(d.dash.lowStock.length)}</b></Link></li>
            <li><Link href="/admin/shifts" data-testid="go-cash-diffs"><span>{`فروق الخزينة عند الإغلاق (آخر ${n(30)} يومًا)`}</span><b>{n(diffs.length)}</b></Link></li>
          </ul>
        </Panel>
        <Panel title="آخر التنبيهات" icon={<Activity size={16} />}>
          {d.alerts.length === 0 ? <p className="ov-empty">لا توجد تنبيهات حالية.</p> : <ul>{d.alerts.slice(0, 4).map((a, i) => <li key={i}><Link href={alertHref(a)}><span>{alertText(a, m)}</span><b>{SEVERITY_AR[a.severity] ?? a.severity} · {when(a.occurredAt, timezone)}</b></Link></li>)}</ul>}
        </Panel>
      </div>

      <details className="ov-more" data-testid="ov-more">
        <summary>المزيد من التفاصيل</summary>
        <div className="ov-grid ov-grid--calm">
          <Panel title="الأكثر مبيعًا" icon={<TrendingUp size={16} />}>
            {d.dash.topProducts.length === 0 ? <p className="ov-empty">لا توجد مبيعات اليوم.</p> : <ul>{d.dash.topProducts.slice(0, 5).map((p) => <li key={p.productId}><span>{p.name}</span><b>{n(p.quantity)} · {m(p.revenue)}</b></li>)}</ul>}
          </Panel>
          <Panel title={`الأجهزة الأكثر نشاطًا (${n(30)} يومًا)`} icon={<Gamepad2 size={16} />}>
            {devs.length === 0 ? <p className="ov-empty">لا توجد جلسات في الفترة.</p> : <ul>{devs.map((x) => <li key={x.deviceId}><span>{x.name}</span><b>{n(x.sessions)} جلسة · {m(x.revenue)}</b></li>)}</ul>}
          </Panel>
          <Panel title="مخزون منخفض" icon={<AlertTriangle size={16} />}>
            {d.dash.lowStock.length === 0 ? <p className="ov-empty">لا توجد منتجات منخفضة المخزون.</p> : <ul>{d.dash.lowStock.slice(0, 6).map((p) => <li key={p.productId}><Link href="/admin/inventory"><span>{p.name}</span><b>{n(p.stockQuantity)} (الحد {n(p.minStock)})</b></Link></li>)}</ul>}
          </Panel>
          <Panel title="فروق الخزينة عند إغلاق الشيفت" icon={<Banknote size={16} />}>
            {diffs.length === 0 ? <p className="ov-empty">{`لا توجد فروق في آخر ${n(30)} يومًا.`}</p> : <ul>{diffs.slice(0, 5).map((s) => <li key={s.shiftId}><Link href={`/admin/shifts/${s.shiftId}`}><span>{s.staffName}</span><b>{m(s.difference ?? 0)}</b></Link></li>)}</ul>}
          </Panel>
        </div>
      </details>
    </>}
  </div>
}

function Stat({ icon, label, value, note, extra, href, id }: { icon: React.ReactNode; label: string; value: string; note: string; extra?: string; href?: string; id: string }) {
  const body = <><div className="ov-stat-head"><span>{label}</span>{icon}</div><div className="ov-stat-value">{value}</div><div className="ov-stat-note">{note}</div>{extra && <div className="ov-stat-note">{extra}</div>}{href && <span className="ov-stat-details">التفاصيل ←</span>}</>
  return href ? <Link href={href} className="ui-card ui-card--padded ov-stat ov-stat-link" data-testid={`stat-${id}`}>{body}</Link> : <div className="ui-card ui-card--padded ov-stat" data-testid={`stat-${id}`}>{body}</div>
}
function Panel({ title, icon, children }: { title: string; icon: React.ReactNode; children: React.ReactNode }) {
  return <section className="ui-card ui-card--padded ov-panel"><h2>{icon}{title}</h2>{children}</section>
}

function Collect({ token, pool, m, onDone }: { token: string; pool: ApiTreasuryPool; m: (v: number) => string; onDone: () => void }) {
  const [amount, setAmount] = useState('')
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState<{ ok: boolean; text: string } | null>(null)
  const key = useRef(newIdempotencyKey())
  const value = parseMoney(amount)
  const valid = Number.isFinite(value) && value > 0 && Math.round(value * 100) === value * 100 && value <= pool.poolTotal && reason.trim().length > 0
  const submit = async () => {
    if (!valid || busy) return
    setBusy(true); setMsg(null)
    try {
      const r = await collectFromTreasury(token, value, reason.trim(), key.current)
      key.current = newIdempotencyKey(); setAmount(''); setReason('')
      setMsg({ ok: true, text: `تم تحصيل ${m(r.amount)}. المتبقي ${m(r.poolAfter)}.` }); onDone()
    } catch (e) { setMsg({ ok: false, text: e instanceof Error ? e.message : 'تعذر التحصيل.' }) }
    finally { setBusy(false) }
  }
  if (pool.poolTotal <= 0) return null
  return <section className="ui-card ui-card--padded" data-testid="treasury-collect">
    <h2>تحصيل من الخزنة</h2>
    <p className="subheading">اللي في الخزنة الآن {m(pool.poolTotal)}. التحصيل بيطلع المبلغ من الدرج، والشيفت الجاي بيفتح بالباقي.</p>
    <div className="ov-collect">
      <label>المبلغ<input inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} data-testid="treasury-amount" /></label>
      <button type="button" className="admin-secondary-button" onClick={() => setAmount(String(pool.poolTotal))} data-testid="treasury-all">كل المبلغ ({m(pool.poolTotal)})</button>
      <label>السبب<input value={reason} onChange={(e) => setReason(e.target.value)} data-testid="treasury-reason" /></label>
      <button type="button" className="admin-primary-button" disabled={!valid || busy} onClick={() => void submit()} data-testid="treasury-submit">{busy ? 'جارٍ التحصيل…' : 'تحصيل'}</button>
      {msg && <p role={msg.ok ? 'status' : 'alert'} data-testid="treasury-msg">{msg.text}</p>}
    </div>
  </section>
}
