'use client'

import { useState } from 'react'
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Empty } from '@/components/ui/empty'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { downloadCsv, toCsv } from '@/lib/csv'
import { toMoney2 } from '@/lib/money-sum'
import { formatCurrency, formatDigits, zonedMidnight, zonedYmd, type DigitMode } from '@/lib/admin-format'
import { dayInstant, formatDay, formatDayMonth } from '@/lib/dates'
import { formatHours, formatSpan } from '@/lib/span'
import { PeriodControl } from '@/components/period-control'
import { MoneyFigures, type MoneyFigure } from '@/components/money-figures'
import { rangeFor, type PeriodPreset } from '@/lib/period'
import { getDailyReport, getDashboard, getDeviceReport, getEmployeeReport, getShiftReport, listSessionCancellations, getTreasuryPool, type ApiDailyRow, type ApiDashboard, type ApiDeviceReportRow, type ApiEmployeeReportRow, type ApiSessionCancellation, type ApiShiftReportRow } from '@/lib/ghost-api'
import Link from 'next/link'
import { sessionCancelReasonLabel } from '@/lib/labels'
import styles from '@/components/admin-employees.module.css'
import reportStyles from '@/components/admin-reports.module.css'

type Props = { token: string; digits: DigitMode; timezone: string }
const pad = (n: number) => String(n).padStart(2, '0')
/** Calendar day on the venue's clock, so the range matches how the server groups days. */
const venueDay = (at: Date, timezone: string) => { const z = zonedYmd(at, timezone); return `${z.y}-${pad(z.m)}-${pad(z.d)}` }
const dayStart = (d: string, timezone: string) => { const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day, timezone).toISOString() }
const dayEnd = (d: string, timezone: string) => { const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day + 1, timezone).toISOString() }
// A calendar day in a table reads as "4 ديسمبر 2026" (owner, 4 Dec 2026); it used to be a reordered numeric pair.
const dayLabel = (iso: string, digits: DigitMode, timezone: string) => formatDay(dayInstant(iso.slice(0, 10)), timezone, digits)
// A chart axis keeps the compact day and month, which the analytics axis already used.
const axisDay = (iso: string, digits: DigitMode) => formatDayMonth(dayInstant(iso.slice(0, 10)), 'UTC', digits)
const tooltipStyle = { contentStyle: { background: 'var(--admin-surface)', border: '1px solid var(--admin-line)', borderRadius: 8, color: 'var(--admin-text)' }, itemStyle: { color: 'var(--admin-text)' }, labelStyle: { color: 'var(--admin-text)' } }
const axisTick = { fill: 'var(--admin-muted)', fontSize: 12 }

function useRange(timezone: string, digits: DigitMode) {
  // Owner, 13 Dec 2026: one period control everywhere, and the screen opens on TODAY.
  const today = () => venueDay(new Date(), timezone)
  const [preset, setPreset] = useState<PeriodPreset>('today')
  const [from, setFrom] = useState(today)
  const [to, setTo] = useState(today)
  const pick = (next: PeriodPreset) => {
    setPreset(next)
    if (next === 'custom') return
    const range = rangeFor(next, venueDay(new Date(), timezone))
    setFrom(range.from)
    setTo(range.to)
  }
  const valid = !!from && !!to && to >= from
  const picker = <PeriodControl preset={preset} from={from} to={to} timezone={timezone} digits={digits} onPreset={pick} onFrom={setFrom} onTo={setTo} invalid={!valid} />
  return { picker, valid, rangeFrom: valid ? dayStart(from, timezone) : '', rangeTo: valid ? dayEnd(to, timezone) : '', label: `${from}_${to}` }
}

function Actions({ onCsv }: { onCsv: () => void }) {
  return <div className={`no-print ${reportStyles.actions}`}><button type="button" onClick={onCsv}>تصدير Excel (CSV)</button>{' '}<button type="button" onClick={() => window.print()}>طباعة / حفظ PDF</button></div>
}

/** Reports: dashboard totals, daily revenue, shifts, employees, devices. All from GET /api/reports/*. */
export function AdminReports({ token, digits, timezone }: Props) {
  const r = useRange(timezone, digits)
  const state = useLoad<{ dash: ApiDashboard; daily: ApiDailyRow[]; shifts: ApiShiftReportRow[]; devices: ApiDeviceReportRow[]; cancellations: ApiSessionCancellation[]; pool: { poolTotal: number } } | null>(async () => {
    if (!r.valid) return null
    // The drawer figure is a balance, not a flow: it is read from the treasury pool and does not move with the period.
    const [dash, daily, shifts, devices, cancellations, pool] = await Promise.all([getDashboard(token, r.rangeFrom, r.rangeTo), getDailyReport(token, r.rangeFrom, r.rangeTo), getShiftReport(token, r.rangeFrom, r.rangeTo), getDeviceReport(token, r.rangeFrom, r.rangeTo), listSessionCancellations(token, { from: r.rangeFrom, to: r.rangeTo }), getTreasuryPool(token)])
    return { dash, daily, shifts, devices, cancellations, pool }
  }, [token, r.rangeFrom, r.rangeTo])
  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  return <div className="admin-page-content">
    <PageHeader title="التقارير" description="أرقام الفترة المختارة، مع تصدير Excel وطباعة." />
    {r.picker}
    <MoneyFigures digits={digits} loading={state.loading} figures={[
      { key: 'revenue', label: 'الإيراد', value: d ? d.dash.netRevenue : null, href: '/admin/reports' },
      { key: 'expenses', label: 'المصروفات', value: d ? d.dash.expenses : null, href: '/admin/expenses' },
      { key: 'withdrawals', label: 'المسحوبات', value: d ? d.dash.withdrawals : null, href: '/admin/reports' },
      { key: 'drawer', label: 'القابل للتحصيل', value: d ? d.pool.poolTotal : null, href: '/admin/cash-reconciliation', note: 'دلوقتي' },
    ] as MoneyFigure[]} />
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {d && <>
      <Actions onCsv={() => {
        downloadCsv(`ghost-report-${r.label}`, toCsv(['القسم', 'البند', 'القيمة'], [
          ['ملخص', 'عدد الفواتير', d.dash.invoiceCount], ['ملخص', 'إجمالي الإيراد', toMoney2(d.dash.grossRevenue)], ['ملخص', 'إيراد الألعاب', toMoney2(d.dash.gamingRevenue)], ['ملخص', 'إيراد المنتجات', toMoney2(d.dash.productRevenue)],
          ['ملخص', 'الخصومات', toMoney2(d.dash.discounts)], ['ملخص', 'المرتجعات', toMoney2(d.dash.refunds)], ['ملخص', 'صافي الإيراد', toMoney2(d.dash.netRevenue)], ['ملخص', 'تكلفة المنتجات', toMoney2(d.dash.productCost)], ['ملخص', 'ربح المنتجات', toMoney2(d.dash.productProfit)],
          ['ملخص', 'المصروفات', toMoney2(d.dash.expenses)], ['ملخص', 'المسحوبات', toMoney2(d.dash.withdrawals)], ['ملخص', 'مشتريات المخزون', toMoney2(d.dash.stockPurchases)], ['ملخص', 'ساعات اللعب', d.dash.gamingHours],
          ...d.daily.map((x) => ['يومي ' + x.date, `فواتير ${x.invoices}`, toMoney2(x.revenue)] as (string | number)[]),
          ...d.devices.map((x) => ['جهاز', `${x.name} (${x.sessions} جلسة، ${x.hours} ساعة)`, toMoney2(x.revenue)] as (string | number)[]),
          ...d.cancellations.map((x) => ['جلسة ملغاة', `${x.deviceName ?? 'جهاز'} · ${x.cancelledByName ?? 'غير معروف'} · ${sessionCancelReasonLabel(x.reason)}`, toMoney2(x.amount)] as (string | number)[]),
        ]))
      }} />
      <section className={`ui-card ui-card--padded ${reportStyles.section}`}><h2>ملخص الفترة</h2>
      <dl className="report-summary">
        <div><dt>عدد الفواتير</dt><dd>{formatDigits(String(d.dash.invoiceCount), digits)}</dd></div>
        <div><dt>إجمالي الإيراد</dt><dd className="admin-mono">{m(d.dash.grossRevenue)}</dd></div>
        <div><dt>إيراد الألعاب</dt><dd className="admin-mono">{m(d.dash.gamingRevenue)}</dd></div>
        <div><dt>إيراد المنتجات</dt><dd className="admin-mono">{m(d.dash.productRevenue)}</dd></div>
        <div><dt>الخصومات</dt><dd className="admin-mono">{m(d.dash.discounts)}</dd></div>
        <div><dt>المرتجعات</dt><dd className="admin-mono">{m(d.dash.refunds)}</dd></div>
        <div><dt>صافي الإيراد</dt><dd className="admin-mono">{m(d.dash.netRevenue)}</dd></div>
        <div><dt>ربح المنتجات</dt><dd className="admin-mono">{m(d.dash.productProfit)}</dd></div>
        <div><dt>المصروفات</dt><dd className="admin-mono">{m(d.dash.expenses)}</dd></div>
        <div><dt>المسحوبات</dt><dd className="admin-mono">{m(d.dash.withdrawals)}</dd></div>
        <div><dt>مشتريات المخزون</dt><dd className="admin-mono">{m(d.dash.stockPurchases)}</dd></div>
        <div><dt>ساعات اللعب</dt><dd>{formatHours(d.dash.gamingHours)}</dd></div>
      </dl></section>
      <section className={`ui-card ui-card--padded ${reportStyles.section}`}><h2>الإيراد اليومي</h2>
      {d.daily.length === 0 ? <p>لا توجد مبيعات في الفترة.</p> : <>
        <p className="subheading">قيمة الإيراد بالجنيه المصري. الأعمدة الخضراء تعرض إجمالي كل يوم.</p><div dir="ltr" className={`no-print ${reportStyles.chart}`}><ResponsiveContainer width="100%" height="100%"><BarChart data={d.daily}><CartesianGrid strokeDasharray="3 3" /><XAxis dataKey="date" tick={axisTick} tickFormatter={(v) => axisDay(String(v), digits)} /><YAxis tick={axisTick} /><Tooltip cursor={{ fill: 'var(--admin-line, #d8dee4)', fillOpacity: 0.25 }} {...tooltipStyle} formatter={(v) => m(Number(v))} labelFormatter={(v) => dayLabel(String(v), digits, timezone)} /><Bar maxBarSize={64} isAnimationActive={false} dataKey="revenue" name="الإيراد" fill="var(--brand-green)" /></BarChart></ResponsiveContainer></div>
        <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">اليوم</th><th scope="col">الفواتير</th><th scope="col">الإيراد</th><th scope="col">ألعاب</th><th scope="col">منتجات</th></tr></thead>
          <tbody>{d.daily.map((x) => <tr key={x.date}><td>{dayLabel(x.date, digits, timezone)}</td><td>{formatDigits(String(x.invoices), digits)}</td><td className="admin-mono">{m(x.revenue)}</td><td className="admin-mono">{m(x.gamingRevenue)}</td><td className="admin-mono">{m(x.productRevenue)}</td></tr>)}</tbody></table></div></>}
      </section><section className={`ui-card ui-card--padded ${reportStyles.section}`}><h2>ملخص الشيفتات</h2><p className="subheading">ملخص سريع. تفاصيل كل شيفت وحركات الخزينة في <Link href="/admin/shifts">صفحة الشيفتات</Link>، وساعات العمل في <Link href="/admin/attendance">الحضور وساعات العمل</Link>.</p>
      {d.shifts.length === 0 ? <p>لا توجد شيفتات في الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">الموظف</th><th scope="col">الفتح</th><th scope="col">الإغلاق</th><th scope="col">مدفوعات الموردين</th><th scope="col">سداد الديون</th><th scope="col">المتوقع</th><th scope="col">المعدود</th><th scope="col">الفرق</th></tr></thead>
        <tbody>{d.shifts.map((x) => <tr key={x.shiftId}><td>{x.staffName}</td><td>{when(x.openedAt, timezone)}</td><td>{when(x.closedAt, timezone)}</td><td className="admin-mono">{m(x.supplierPayments ?? 0)}</td><td className="admin-mono">{m(x.debtPayments ?? 0)}</td><td className="admin-mono">{m(x.expectedCash)}</td><td className="admin-mono">{x.actualCash === null ? '—' : m(x.actualCash)}</td><td className="admin-mono">{x.difference === null ? '—' : m(x.difference)}</td></tr>)}</tbody></table></div>}
      </section><section className={`ui-card ui-card--padded ${reportStyles.section}`}><h2>الأجهزة</h2><p className="subheading">وقت التشغيل دون الإيقاف المؤقت. إيراد الأجهزة تقديري حسب الوقت وسعر الساعة قبل تقريب الفاتورة.</p>
      {d.devices.length === 0 ? <p>لا توجد بيانات أجهزة.</p> : <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">الجهاز</th><th scope="col">الجلسات</th><th scope="col">الساعات</th><th scope="col">الإيراد</th></tr></thead>
        <tbody>{d.devices.map((x) => <tr key={x.deviceId}><td>{x.name}</td><td>{formatDigits(String(x.sessions), digits)}</td><td>{formatHours(x.hours)}</td><td className="admin-mono">{m(x.revenue)}</td></tr>)}</tbody></table></div>}
      </section><section className={`ui-card ui-card--padded ${reportStyles.section}`} data-testid="report-cancellations"><h2>الجلسات الملغاة</h2>
      <p className="subheading">كل جلسة أُلغيت أو أُلغيت إداريًا في الفترة: مين ألغاها، إمتى، وليه، ووقت اللعب اللي اتنازلنا عنه. الإلغاء داخل أول دقائق مجاني بالكامل ولا يُسجَّل عجز على الموظف.</p>
      {d.cancellations.length === 0 ? <p>لا توجد جلسات ملغاة في الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">الجهاز</th><th scope="col">الموظف</th><th scope="col">بدأت</th><th scope="col">أُلغيت</th><th scope="col">ألغاها</th><th scope="col">السبب</th><th scope="col">وقت اللعب</th><th scope="col">المبلغ</th></tr></thead>
        <tbody>{d.cancellations.map((x) => <tr key={x.sessionId}><td>{x.deviceName ?? '—'}</td><td>{x.staffName ?? '—'}</td><td>{when(x.startedAt, timezone)}</td><td>{when(x.cancelledAt, timezone)}</td><td>{x.cancelledByName ?? '—'}{x.isVoided ? ' (إلغاء إداري)' : ''}</td><td>{sessionCancelReasonLabel(x.reason)}</td><td>{formatSpan(x.playedSeconds)}</td><td className="admin-mono">{m(x.amount)}</td></tr>)}</tbody></table></div>}
      </section><section className={`ui-card ui-card--padded ${reportStyles.section}`}><h2>الأكثر مبيعًا</h2>
      {d.dash.topProducts.length === 0 ? <p>لا توجد مبيعات منتجات.</p> : <ul>{d.dash.topProducts.map((p) => <li key={p.productId}>{p.name} × {formatDigits(String(p.quantity), digits)} · {m(p.revenue)}</li>)}</ul>}
    </section></>}
  </div>
}

/** Employees page: per-employee totals from GET /api/reports/employees. */
export function AdminEmployees({ token, digits, timezone }: Props) {
  const r = useRange(timezone, digits)
  const state = useLoad<ApiEmployeeReportRow[] | null>(async () => r.valid ? getEmployeeReport(token, r.rangeFrom, r.rangeTo) : null, [token, r.rangeFrom, r.rangeTo])
  const rows = state.data ?? []
  const m = (v: number) => formatCurrency(v, digits)
  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader title="الموظفون" description="أداء كل موظف في الفترة. لإضافة موظف أو تغيير كلمة مروره افتح صفحة المستخدمين." />
    {r.picker}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {state.data && rows.length === 0 && <Empty className={styles.empty} title="لا توجد بيانات موظفين في الفترة." />}
    {rows.length > 0 && <>
      <Actions onCsv={() => downloadCsv(`ghost-employees-${r.label}`, toCsv(['الموظف', 'الشيفتات', 'الفواتير', 'الإيراد', 'المصروفات', 'المسحوبات', 'فروق الخزينة'], rows.map((x) => [x.staffName, x.shifts, x.invoices, toMoney2(x.revenue), toMoney2(x.expenses), toMoney2(x.withdrawals), toMoney2(x.cashDifferences)])))} />
      <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`}><thead><tr><th scope="col">الموظف</th><th scope="col">الشيفتات</th><th scope="col">الفواتير</th><th scope="col">الإيراد</th><th scope="col">المصروفات</th><th scope="col">المسحوبات</th><th scope="col">فروق الخزينة</th></tr></thead>
        <tbody>{rows.map((x) => <tr key={x.staffUserId}><td>{x.staffName}</td><td>{formatDigits(String(x.shifts), digits)}</td><td>{formatDigits(String(x.invoices), digits)}</td><td className="admin-mono">{m(x.revenue)}</td><td className="admin-mono">{m(x.expenses)}</td><td className="admin-mono">{m(x.withdrawals)}</td><td className="admin-mono">{m(x.cashDifferences)}</td></tr>)}</tbody></table></div></>}
  </div>
}

/** Analytics: revenue split and device usage charts from the same report endpoints. No invented figures. */
export function AdminAnalytics({ token, digits, timezone }: Props) {
  const r = useRange(timezone, digits)
  const state = useLoad<{ daily: ApiDailyRow[]; devices: ApiDeviceReportRow[] } | null>(async () => {
    if (!r.valid) return null
    const [daily, devices] = await Promise.all([getDailyReport(token, r.rangeFrom, r.rangeTo), getDeviceReport(token, r.rangeFrom, r.rangeTo)])
    return { daily, devices }
  }, [token, r.rangeFrom, r.rangeTo])
  const d = state.data
  const hasRevenue = !!d?.daily.some((row) => row.gamingRevenue !== 0 || row.productRevenue !== 0)
  const usedDevices = d?.devices.filter((row) => row.hours > 0) ?? []
  const money = (v: number) => formatCurrency(v, digits)
  const duration = (hours: number) => hours === 0 ? 'بدون استخدام' : formatHours(hours)
  const date = (iso: string) => formatDayMonth(dayInstant(iso.slice(0, 10)), 'UTC', digits)
  return <div className="admin-page-content">
    <PageHeader title="التحليلات" description="تابع مصادر الإيراد ووقت تشغيل كل جهاز خلال الفترة المختارة." />
    {r.picker}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {d && (d.daily.length === 0 && d.devices.length === 0 ? <p>لا توجد بيانات في الفترة.</p> : <div className={reportStyles.sections}>
      <section className={`ui-card ui-card--padded ${reportStyles.section}`} aria-label="الإيراد اليومي">
        <h2>الإيراد اليومي</h2>
        {!hasRevenue && <Empty title="لا توجد إيرادات في الفترة" description="ستظهر المقارنة بين الألعاب والمنتجات بعد تسجيل أول فاتورة. جرّب فترة أخرى لعرض نشاط سابق." />}
        {hasRevenue && <p>قيمة الإيراد بالجنيه المصري. كل عمود يجمع إيراد الألعاب والمنتجات في اليوم نفسه.</p>}
        {hasRevenue && <div className="chart-legend">
          <span><i className={`${reportStyles.swatch} ${reportStyles.swatchGames}`} />الألعاب</span>
          <span><i className={`${reportStyles.swatch} ${reportStyles.swatchProducts}`} />المنتجات</span>
        </div>}
        {hasRevenue && <div dir="ltr" className={reportStyles.chartTall}><ResponsiveContainer width="100%" height="100%"><BarChart data={d.daily} margin={{ top: 16, right: 16, left: 8, bottom: 16 }}><CartesianGrid stroke="var(--admin-line)" strokeDasharray="3 3" vertical={false} /><XAxis dataKey="date" tick={axisTick} tickFormatter={(v) => date(String(v))} tickMargin={12} /><YAxis tick={axisTick} tickFormatter={(v) => formatDigits(String(v), digits)} width={60} /><Tooltip cursor={{ fill: 'var(--admin-line, #d8dee4)', fillOpacity: 0.25 }} {...tooltipStyle} labelFormatter={(v) => date(String(v))} formatter={(v) => money(Number(v))} /><Bar isAnimationActive={false} dataKey="gamingRevenue" name="الألعاب" stackId="a" fill="var(--brand-green)" maxBarSize={64} /><Bar isAnimationActive={false} dataKey="productRevenue" name="المنتجات" stackId="a" fill="var(--brand-gold)" maxBarSize={64} radius={[4, 4, 0, 0]} /></BarChart></ResponsiveContainer></div>}
      </section>
      <section className={`ui-card ui-card--padded ${reportStyles.section}`} aria-label="استخدام الأجهزة">
        <h2>وقت استخدام الأجهزة</h2>
        {usedDevices.length === 0 && <Empty title="لا يوجد وقت تشغيل مسجّل في الفترة" description="الأجهزة المحفوظة موجودة في الجدول أدناه. وقت التشغيل يظهر بعد بدء جلسة." />}
        {usedDevices.length > 0 && <p>المدة بالدقائق، دون الإيقاف المؤقت. مرّر على العمود لرؤية الوقت.</p>}
        {usedDevices.length > 0 && <div dir="ltr" style={{ height: Math.max(240, usedDevices.length * 48 + 48) }}><ResponsiveContainer width="100%" height="100%"><BarChart layout="vertical" data={usedDevices.map((v) => ({ ...v, minutes: v.hours * 60 }))} margin={{ top: 8, right: 24, left: 8, bottom: 8 }}><CartesianGrid stroke="var(--admin-line)" strokeDasharray="3 3" horizontal={false} /><XAxis type="number" tick={axisTick} tickFormatter={(v) => formatDigits(String(v), digits)} /><YAxis type="category" dataKey="name" tick={axisTick} width={100} /><Tooltip cursor={{ fill: 'var(--admin-line, #d8dee4)', fillOpacity: 0.25 }} {...tooltipStyle} formatter={(v) => duration(Number(v) / 60)} /><Bar isAnimationActive={false} dataKey="minutes" name="مدة التشغيل" fill="var(--brand-gold)" maxBarSize={24} radius={[0, 4, 4, 0]} /></BarChart></ResponsiveContainer></div>}
        <div className="admin-table-scroll"><table className="admin-data-table"><caption>تفاصيل استخدام الأجهزة</caption><thead><tr><th scope="col">الجهاز</th><th scope="col">عدد الجلسات</th><th scope="col">وقت الاستخدام</th></tr></thead><tbody>{d.devices.map((v) => <tr key={v.deviceId}><td>{v.name}</td><td>{formatDigits(String(v.sessions), digits)}</td><td>{duration(v.hours)}</td></tr>)}</tbody></table></div>
      </section>
    </div>)}
  </div>
}
