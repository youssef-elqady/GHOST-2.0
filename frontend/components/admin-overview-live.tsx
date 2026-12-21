'use client'

import { greetingText } from '@/lib/greeting'
import { useAdminAuth } from '@/lib/admin-auth'
import { useEffect, useMemo, useRef, useState } from 'react'
import Link from 'next/link'
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { ChevronLeft } from 'lucide-react'
import { when } from '@/components/admin-common'
import { formatCurrency, formatDigits, zonedMidnight, zonedYmd, type DigitMode } from '@/lib/admin-format'
import { formatClock, formatDay, formatDayMonth, formatMonth, VENUE_TZ } from '@/lib/dates'
import {
  getCurrentBusinessDay, getDailyReport, getDashboard, getDeviceReport, getShiftCash, getShiftReport,
  getTreasuryPool, getVenueToday, listAlerts, listShifts, openBusinessDay,
  type ApiAlert, type ApiBusinessDay, type ApiCashSummary, type ApiDailyRow, type ApiDashboard, type ApiDeviceReportRow,
  type ApiShift, type ApiShiftReportRow, type ApiTreasuryPool,
} from '@/lib/ghost-api'
import { sumMoney, toMoney2 } from '@/lib/money-sum'
import s from '@/components/admin-overview.module.css'

/*
  نظرة عامة: تركيب ثابت واحد — رقم واحد كبير، سطر تلات أرقام، رسم بياني واحد، جدول واحد،
  وصفر كروت. كل رقم قابل للتفصيل باب بيتفتح على صفحته (docs/design/GHOST-SCREEN-LANGUAGE.md).
  العرض فقط: مفيش هنا أي حساب جديد — الأرقام كلها من نفس نقاط النهاية اللي كانت بتستخدم قبل كده.
*/

type Period = 'day' | 'week' | 'month'
const PERIODS: { id: Period; label: string }[] = [{ id: 'day', label: 'يومي' }, { id: 'week', label: 'أسبوعي' }, { id: 'month', label: 'شهري' }]
const addDays = (d: Date, n: number) => { const x = new Date(d); x.setDate(x.getDate() + n); return x }
const pad = (n: number) => String(n).padStart(2, '0')
const ymd = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
const parseYmd = (str: string) => { const [y, m, d] = str.slice(0, 10).split('-').map(Number); return new Date(y, m - 1, d) }
const weekStart = (d: Date) => addDays(d, -((d.getDay() + 1) % 7)) // weeks start on Saturday

/** Sum the server's daily rows into day, week or month buckets. Nothing is estimated: a bucket is the sum of its rows. */
export function bucketize(rows: ApiDailyRow[], period: Period, today: Date): { key: string; label: string; gaming: number; products: number; revenue: number; discounts: number }[] {
  const count = 12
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

type Data = {
  dash: ApiDashboard; yesterday: ApiDashboard; daily: ApiDailyRow[]; devices: ApiDeviceReportRow[]; shifts: ApiShiftReportRow[]
  open: { shift: ApiShift; cash: ApiCashSummary }[]; pool: ApiTreasuryPool; alerts: ApiAlert[]
  day: ApiBusinessDay | null; venueDate: string
}

export function AdminOverviewLive({ token, digits, timezone }: { token: string; digits: DigitMode; timezone: string }) {
  const me = useAdminAuth().user
  const [period, setPeriod] = useState<Period>('day')
  const [openingDay, setOpeningDay] = useState(false)
  const state = useLiveLoad<Data>(async () => {
    const z = zonedYmd(new Date(), timezone)
    const at = (dayOffset: number, monthOffset = 0) => zonedMidnight(z.y, z.m + monthOffset, monthOffset ? 1 : z.d + dayOffset, timezone)
    const t0 = at(0); const t1 = at(1); const y0 = at(-1); const m0 = at(0, -11)
    const iso = (d: Date) => d.toISOString()
    const [dash, yesterday, daily, devices, shifts, openList, alerts, pool, day, venue] = await Promise.all([
      getDashboard(token, iso(t0), iso(t1)), getDashboard(token, iso(y0), iso(t0)), getDailyReport(token, iso(m0), iso(t1)),
      getDeviceReport(token, iso(at(-29)), iso(t1)), getShiftReport(token, iso(at(-29)), iso(t1)), listShifts(token, { status: 'Open', pageSize: 20 }),
      listAlerts(token), getTreasuryPool(token), getCurrentBusinessDay(token), getVenueToday(token),
    ])
    const open = await Promise.all(openList.items.map(async (shift) => ({ shift, cash: await getShiftCash(token, shift.id) })))
    return { dash, yesterday, daily, devices, shifts, open, alerts, pool, day, venueDate: venue.date }
  })
  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number | string) => formatDigits(String(v), digits)

  const z = zonedYmd(new Date(), timezone)
  const todayKey = `${z.y}-${pad(z.m)}-${pad(z.d)}`
  const buckets = useMemo(() => (d ? bucketize(d.daily, period, new Date(z.y, z.m - 1, z.d)) : []), [d, period, z.y, z.m, z.d])
  // The period's revenue is what the venue recorded - the invoice totals, after the discount - not the two activity
  // columns added together. They differ by the discount, which is printed on the same line (15 Dec 2026).
  const periodTotal = sumMoney(buckets.map((b) => b.revenue))
  const gamingTotal = sumMoney(buckets.map((b) => b.gaming))
  const productsTotal = sumMoney(buckets.map((b) => b.products))
  const chartData = buckets.map((b) => ({ name: b.label, gaming: Math.round(b.gaming * 100) / 100, products: Math.round(b.products * 100) / 100 }))

  const revenue = d ? d.dash.grossRevenue : 0
  const expenses = d ? d.dash.expenses : 0
  const advances = d ? d.dash.withdrawals : 0
  const net = sumMoney([revenue, -expenses, -advances])
  const drawer = d ? sumMoney(d.open.map((o) => o.cash.expectedCash)) : 0
  const diffs = d ? d.shifts.filter((x) => x.status !== 'Open' && x.difference !== null && x.difference !== 0) : []
  const todayShifts = d ? d.shifts
    .filter((x) => { const dz = zonedYmd(new Date(x.openedAt), timezone); return `${dz.y}-${pad(dz.m)}-${pad(dz.d)}` === todayKey })
    .sort((a, b) => a.openedAt.localeCompare(b.openedAt)) : []
  const shiftNet = (x: ApiShiftReportRow) => sumMoney([x.salesCash, -x.expenses, -x.withdrawals])
  const totals = {
    sales: sumMoney(todayShifts.map((x) => x.salesCash)),
    expenses: sumMoney(todayShifts.map((x) => x.expenses)),
    advances: sumMoney(todayShifts.map((x) => x.withdrawals)),
    net: sumMoney(todayShifts.map(shiftNet)),
    difference: sumMoney(todayShifts.filter((x) => x.difference !== null).map((x) => x.difference ?? 0)),
  }
  const pendingPricing = d ? d.dash.pendingPricingProducts : 0
  const lowStock = d ? d.dash.lowStock.length : 0
  const venueLabel = d ? formatDay(d.venueDate, 'UTC', digits) : '—'
  const openLabel = d ? (d.open.length === 1 ? 'شيفت مفتوح واحد' : `${n(d.open.length)} شيفت مفتوح`) : ''

  const openDay = async () => {
    if (!d) return
    setOpeningDay(true)
    try { await openBusinessDay(token, d.venueDate); state.refresh() } catch { /* the line below carries the state */ } finally { setOpeningDay(false) }
  }

  return <div className={`admin-page-content ${s.screen}`} data-screen="overview">
    <header className={s.head}>
      <div>
        <h1 className={s.title}>نظرة عامة</h1>
        <p className={s.context}>
          {venueLabel} · {openLabel}
          {d && !d.day && <> · <button type="button" className={s.inlineAction} disabled={openingDay} onClick={() => void openDay()}>{openingDay ? 'جارٍ فتح يوم العمل…' : 'فتح يوم العمل'}</button></>}
          <span className={state.error ? s.stale : undefined}> · {state.refreshing ? 'جارٍ تحديث الأرقام…' : state.updatedAt ? `آخر تحديث ${when(state.updatedAt, timezone)}` : 'جارٍ تحميل الأرقام…'}</span>
        </p>
      </div>
      <div className={s.periods} role="tablist" aria-label="الفترة">
        {PERIODS.map((p) => <button key={p.id} role="tab" type="button" aria-selected={period === p.id} className={period === p.id ? s.periodOn : s.periodOff} onClick={() => setPeriod(p.id)}>{p.label}</button>)}
      </div>
    </header>

    {state.loading && <OverviewSkeleton />}

    {!state.loading && state.error && !d && <p className={s.errorLine} role="alert">{state.error} <button type="button" className={s.inlineAction} onClick={state.refresh}>إعادة المحاولة</button></p>}

    {d && <>
      <section className={s.heroZone} aria-label="القابل للتحصيل الآن">
        <p className={s.heroLabel}>القابل للتحصيل الآن</p>
        <Link href="/admin/collections" className={s.heroDoor} data-hero>
          <span className={s.heroValue}>{m(drawer)}</span>
          <ChevronLeft aria-hidden className={s.chevron} />
        </Link>
        <p className={s.heroNote}>{d.pool.openShiftId ? 'في درج الشيفت المفتوح' : drawer > 0 ? 'من آخر شيفت اتقفل' : 'مفيش مبلغ للتحصيل دلوقتي'}</p>
      </section>

      <dl className={s.trio}>
        <div className={s.trioCell}>
          <dt>إيراد اليوم</dt>
          <dd><Link href="/admin/sales" className={s.door}>{m(revenue)}</Link></dd>
        </div>
        <div className={s.trioCell}>
          <dt>مصروفات اليوم</dt>
          <dd><Link href="/admin/expenses" className={s.door}>{m(expenses)}</Link></dd>
        </div>
        <div className={s.trioCell}>
          <dt>صافي اليوم</dt>
          <dd><Link href="/admin/profit" className={s.door}>{m(net)}</Link></dd>
        </div>
      </dl>

      <section className={s.chartZone} aria-label="الإيراد">
        <div className={s.zoneHead}>
          <h2 className={s.zoneTitle}>الإيراد</h2>
          <p className={s.series}><i className={s.seriesGaming} aria-hidden />وقت اللعب <i className={s.seriesProducts} aria-hidden />المنتجات</p>
        </div>
        <p className={s.chartTotal} data-testid="chart-total" data-gaming={toMoney2(gamingTotal)} data-products={toMoney2(productsTotal)} data-total={toMoney2(periodTotal)}>
          إجمالي الفترة {m(periodTotal)} · وقت اللعب {m(gamingTotal)} · المنتجات {m(productsTotal)}
        </p>
        {periodTotal > 0
          ? <div className={s.chartBox} dir="ltr"><ResponsiveContainer width="100%" height={150}>
              <BarChart data={chartData} margin={{ top: 8, right: 8, left: 0, bottom: 0 }} barCategoryGap="28%">
                <CartesianGrid vertical={false} stroke="var(--line)" />
                <XAxis dataKey="name" tickLine={false} axisLine={false} fontSize={12} tick={{ fill: 'var(--muted)' }} />
                <YAxis tickLine={false} axisLine={false} fontSize={12} width={52} tick={{ fill: 'var(--muted)' }} />
                <Tooltip contentStyle={{ background: 'var(--card)', border: '1px solid var(--line)', borderRadius: 8 }} itemStyle={{ color: 'var(--foreground)' }} labelStyle={{ color: 'var(--foreground)' }} cursor={{ fill: 'var(--line)', opacity: 0.35 }} formatter={(v) => m(Number(v))} />
                <Bar isAnimationActive={false} dataKey="gaming" name="وقت اللعب" stackId="r" fill="var(--chart-gaming)" />
                <Bar isAnimationActive={false} dataKey="products" name="المنتجات" stackId="r" fill="var(--chart-products)" />
              </BarChart>
            </ResponsiveContainer></div>
          : <p className={s.emptyLine}>لا يوجد إيراد في الفترة دي لسه.</p>}
      </section>

      <section className={s.tableZone} aria-label="شيفتات اليوم">
        <h2 className={s.zoneTitle}>شيفتات اليوم</h2>
        {todayShifts.length === 0
          ? <p className={s.emptyLine}>لا يوجد شيفت اتفتح النهارده لسه.</p>
          : <table className={s.table}>
              <thead>
                <tr>
                  <th scope="col">الشيفت</th><th scope="col">من</th><th scope="col">إلى</th>
                  <th scope="col" className={s.num}>إيراد</th><th scope="col" className={s.num}>سلف</th>
                  <th scope="col" className={s.num}>مصروفات</th><th scope="col" className={s.num}>صافي</th>
                  <th scope="col" className={s.num}>فرق الخزينة</th>
                </tr>
              </thead>
              <tbody>
                {todayShifts.map((x) => <tr key={x.shiftId}>
                  <th scope="row" className={s.rowName}><Link href={`/admin/shifts/${x.shiftId}`} className={s.door}>{x.staffName || '—'}</Link></th>
                  <td className={s.muted}>{formatClock(x.openedAt, timezone, digits)}</td>
                  <td className={s.muted}>{x.closedAt ? formatClock(x.closedAt, timezone, digits) : <span className={s.openTag}>مفتوح</span>}</td>
                  <td className={s.num}><Link href={`/admin/shifts/${x.shiftId}`} className={s.door}>{m(x.salesCash)}</Link></td>
                  <td className={s.num}><Link href={`/admin/shifts/${x.shiftId}`} className={s.door}>{m(x.withdrawals)}</Link></td>
                  <td className={s.num}><Link href={`/admin/shifts/${x.shiftId}`} className={s.door}>{m(x.expenses)}</Link></td>
                  <td className={s.num}><Link href={`/admin/shifts/${x.shiftId}`} className={s.door}>{m(shiftNet(x))}</Link></td>
                  <td className={`${s.num} ${x.difference === null ? s.muted : x.difference < 0 ? s.diff : x.difference > 0 ? s.surplus : s.muted}`}>{x.difference === null ? '—' : m(x.difference)}</td>
                </tr>)}
              </tbody>
              <tfoot>
                <tr>
                  <th scope="row" className={s.totalLabel}>إجمالي اليوم</th>
                  <td /><td />
                  <td className={s.num}>{m(totals.sales)}</td>
                  <td className={s.num}>{m(totals.advances)}</td>
                  <td className={s.num}>{m(totals.expenses)}</td>
                  <td className={s.num}>{m(totals.net)}</td>
                  <td className={`${s.num} ${totals.difference < 0 ? s.diff : totals.difference > 0 ? s.surplus : ''}`}>{m(totals.difference)}</td>
                </tr>
              </tfoot>
            </table>}
      </section>

      <p className={s.attention}>
        <Link href="/admin/products" data-testid="go-pricing">{n(pendingPricing)} بانتظار التسعير</Link>
        <span className={s.dot}>·</span>
        <Link href="/admin/inventory" data-testid="go-low-stock">{n(lowStock)} منخفض المخزون</Link>
        <span className={s.dot}>·</span>
        <Link href="/admin/shifts" data-testid="go-cash-diffs">{n(diffs.length)} فرق خزينة في آخر ٣٠ يوم</Link>
      </p>
    </>}
  </div>
}

/** The loading state keeps the composition: the page must not jump when the numbers land. */
function OverviewSkeleton() {
  return <div aria-hidden="true" className={s.skeleton}>
    <div className={s.skeletonHero} />
    <div className={s.skeletonTrio}>{[0, 1, 2].map((i) => <span key={i} />)}</div>
    <div className={s.skeletonChart} />
    <div className={s.skeletonRows}>{[0, 1, 2, 3].map((i) => <span key={i} />)}</div>
  </div>
}
