'use client'

import { useState } from 'react'
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { downloadCsv, toCsv } from '@/lib/csv'
import { formatCurrency, formatDigits, zonedMidnight, zonedYmd, type DigitMode } from '@/lib/admin-format'
import { getDailyReport, getDashboard, getDeviceReport, getEmployeeReport, getShiftReport, type ApiDailyRow, type ApiDashboard, type ApiDeviceReportRow, type ApiEmployeeReportRow, type ApiShiftReportRow } from '@/lib/ghost-api'
import Link from 'next/link'

type Props = { token: string; digits: DigitMode; timezone: string }
const pad = (n: number) => String(n).padStart(2, '0')
/** Calendar day on the venue's clock, so the range matches how the server groups days. */
const venueDay = (at: Date, timezone: string) => { const z = zonedYmd(at, timezone); return `${z.y}-${pad(z.m)}-${pad(z.d)}` }
const dayStart = (d: string, timezone: string) => { const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day, timezone).toISOString() }
const dayEnd = (d: string, timezone: string) => { const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day + 1, timezone).toISOString() }
const dayLabel = (iso: string, digits: DigitMode) => formatDigits(iso.slice(0, 10).split('-').reverse().join('/'), digits)
const tooltipStyle = { contentStyle: { background: 'var(--admin-surface)', border: '1px solid var(--admin-line)', borderRadius: 8, color: 'var(--admin-text)' }, itemStyle: { color: 'var(--admin-text)' }, labelStyle: { color: 'var(--admin-text)' } }
const axisTick = { fill: 'var(--admin-muted)', fontSize: 12 }

function useRange(timezone: string) {
  const [from, setFrom] = useState(() => venueDay(new Date(Date.now() - 6 * 86_400_000), timezone))
  const [to, setTo] = useState(() => venueDay(new Date(), timezone))
  const valid = !!from && !!to && to >= from
  const picker = <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' }} className="no-print">
    <label>من <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
    <label>إلى <input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></label>
    {!valid && <span role="alert" className="admin-login-error">اختر فترة صحيحة.</span>}
  </div>
  return { picker, valid, rangeFrom: valid ? dayStart(from, timezone) : '', rangeTo: valid ? dayEnd(to, timezone) : '', label: `${from}_${to}` }
}

function Actions({ onCsv }: { onCsv: () => void }) {
  return <div className="no-print"><button type="button" onClick={onCsv}>تصدير Excel (CSV)</button>{' '}<button type="button" onClick={() => window.print()}>طباعة / حفظ PDF</button></div>
}

/** Reports: dashboard totals, daily revenue, shifts, employees, devices. All from GET /api/reports/*. */
export function AdminReports({ token, digits, timezone }: Props) {
  const r = useRange(timezone)
  const state = useLoad<{ dash: ApiDashboard; daily: ApiDailyRow[]; shifts: ApiShiftReportRow[]; devices: ApiDeviceReportRow[] } | null>(async () => {
    if (!r.valid) return null
    const [dash, daily, shifts, devices] = await Promise.all([getDashboard(token, r.rangeFrom, r.rangeTo), getDailyReport(token, r.rangeFrom, r.rangeTo), getShiftReport(token, r.rangeFrom, r.rangeTo), getDeviceReport(token, r.rangeFrom, r.rangeTo)])
    return { dash, daily, shifts, devices }
  }, [token, r.rangeFrom, r.rangeTo])
  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  return <div className="admin-page-content">
    <PageHeader title="التقارير" description="أرقام الفترة المختارة، مع تصدير Excel وطباعة." />
    {r.picker}
    <Status loading={state.loading} error={state.error} />
    {d && <>
      <Actions onCsv={() => {
        downloadCsv(`ghost-report-${r.label}`, toCsv(['القسم', 'البند', 'القيمة'], [
          ['ملخص', 'عدد الفواتير', d.dash.invoiceCount], ['ملخص', 'إجمالي الإيراد', d.dash.grossRevenue], ['ملخص', 'إيراد الألعاب', d.dash.gamingRevenue], ['ملخص', 'إيراد المنتجات', d.dash.productRevenue],
          ['ملخص', 'الخصومات', d.dash.discounts], ['ملخص', 'المرتجعات', d.dash.refunds], ['ملخص', 'صافي الإيراد', d.dash.netRevenue], ['ملخص', 'تكلفة المنتجات', d.dash.productCost], ['ملخص', 'ربح المنتجات', d.dash.productProfit],
          ['ملخص', 'المصروفات', d.dash.expenses], ['ملخص', 'المسحوبات', d.dash.withdrawals], ['ملخص', 'مشتريات المخزون', d.dash.stockPurchases], ['ملخص', 'ساعات اللعب', d.dash.gamingHours],
          ...d.daily.map((x) => ['يومي ' + x.date, `فواتير ${x.invoices}`, x.revenue] as (string | number)[]),
          ...d.devices.map((x) => ['جهاز', `${x.name} (${x.sessions} جلسة، ${x.hours} ساعة)`, x.revenue] as (string | number)[]),
        ]))
      }} />
      <h2>الملخص</h2>
      <dl>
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
        <div><dt>ساعات اللعب</dt><dd>{formatDigits(String(d.dash.gamingHours), digits)}</dd></div>
      </dl>
      <h2>الإيراد اليومي</h2>
      {d.daily.length === 0 ? <p>لا توجد مبيعات في الفترة.</p> : <>
        <div style={{ height: 240 }} className="no-print"><ResponsiveContainer width="100%" height="100%"><BarChart data={d.daily}><CartesianGrid strokeDasharray="3 3" /><XAxis dataKey="date" tick={axisTick} tickFormatter={(v) => dayLabel(String(v), digits)} /><YAxis tick={axisTick} /><Tooltip {...tooltipStyle} /><Bar dataKey="revenue" name="الإيراد" fill="var(--brand-green)" /></BarChart></ResponsiveContainer></div>
        <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">اليوم</th><th scope="col">الفواتير</th><th scope="col">الإيراد</th><th scope="col">ألعاب</th><th scope="col">منتجات</th></tr></thead>
          <tbody>{d.daily.map((x) => <tr key={x.date}><td>{dayLabel(x.date, digits)}</td><td>{formatDigits(String(x.invoices), digits)}</td><td className="admin-mono">{m(x.revenue)}</td><td className="admin-mono">{m(x.gamingRevenue)}</td><td className="admin-mono">{m(x.productRevenue)}</td></tr>)}</tbody></table></div></>}
      <h2>ملخص الشيفتات</h2><p className="subheading">ملخص سريع. تفاصيل كل شيفت وحركات الخزينة في <Link href="/admin/shifts">صفحة الشيفتات</Link>، وساعات العمل في <Link href="/admin/attendance">الحضور وساعات العمل</Link>.</p>
      {d.shifts.length === 0 ? <p>لا توجد شيفتات في الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">الموظف</th><th scope="col">الفتح</th><th scope="col">الإغلاق</th><th scope="col">مدفوعات الموردين</th><th scope="col">سداد الديون</th><th scope="col">المتوقع</th><th scope="col">المعدود</th><th scope="col">الفرق</th></tr></thead>
        <tbody>{d.shifts.map((x) => <tr key={x.shiftId}><td>{x.staffName}</td><td>{when(x.openedAt, timezone)}</td><td>{when(x.closedAt, timezone)}</td><td className="admin-mono">{m(x.supplierPayments ?? 0)}</td><td className="admin-mono">{m(x.debtPayments ?? 0)}</td><td className="admin-mono">{m(x.expectedCash)}</td><td className="admin-mono">{x.actualCash === null ? '—' : m(x.actualCash)}</td><td className="admin-mono">{x.difference === null ? '—' : m(x.difference)}</td></tr>)}</tbody></table></div>}
      <h2>الأجهزة</h2>
      {d.devices.length === 0 ? <p>لا توجد بيانات أجهزة.</p> : <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">الجهاز</th><th scope="col">الجلسات</th><th scope="col">الساعات</th><th scope="col">الإيراد</th></tr></thead>
        <tbody>{d.devices.map((x) => <tr key={x.deviceId}><td>{x.name}</td><td>{formatDigits(String(x.sessions), digits)}</td><td>{formatDigits(String(x.hours), digits)}</td><td className="admin-mono">{m(x.revenue)}</td></tr>)}</tbody></table></div>}
      <h2>الأكثر مبيعًا</h2>
      {d.dash.topProducts.length === 0 ? <p>لا توجد مبيعات منتجات.</p> : <ul>{d.dash.topProducts.map((p) => <li key={p.productId}>{p.name} × {formatDigits(String(p.quantity), digits)} · {m(p.revenue)}</li>)}</ul>}
    </>}
  </div>
}

/** Employees page: per-employee totals from GET /api/reports/employees. */
export function AdminEmployees({ token, digits, timezone }: Props) {
  const r = useRange(timezone)
  const state = useLoad<ApiEmployeeReportRow[] | null>(async () => r.valid ? getEmployeeReport(token, r.rangeFrom, r.rangeTo) : null, [token, r.rangeFrom, r.rangeTo])
  const rows = state.data ?? []
  const m = (v: number) => formatCurrency(v, digits)
  return <div className="admin-page-content">
    <PageHeader title="الموظفون" description="أداء كل موظف في الفترة. لإضافة موظف أو تغيير كلمة مروره افتح صفحة المستخدمين." />
    {r.picker}
    <Status loading={state.loading} error={state.error} />
    {state.data && rows.length === 0 && <p>لا توجد بيانات موظفين في الفترة.</p>}
    {rows.length > 0 && <>
      <Actions onCsv={() => downloadCsv(`ghost-employees-${r.label}`, toCsv(['الموظف', 'الشيفتات', 'الفواتير', 'الإيراد', 'المصروفات', 'المسحوبات', 'فروق الخزينة'], rows.map((x) => [x.staffName, x.shifts, x.invoices, x.revenue, x.expenses, x.withdrawals, x.cashDifferences])))} />
      <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">الموظف</th><th scope="col">الشيفتات</th><th scope="col">الفواتير</th><th scope="col">الإيراد</th><th scope="col">المصروفات</th><th scope="col">المسحوبات</th><th scope="col">فروق الخزينة</th></tr></thead>
        <tbody>{rows.map((x) => <tr key={x.staffUserId}><td>{x.staffName}</td><td>{formatDigits(String(x.shifts), digits)}</td><td>{formatDigits(String(x.invoices), digits)}</td><td className="admin-mono">{m(x.revenue)}</td><td className="admin-mono">{m(x.expenses)}</td><td className="admin-mono">{m(x.withdrawals)}</td><td className="admin-mono">{m(x.cashDifferences)}</td></tr>)}</tbody></table></div></>}
  </div>
}

/** Analytics: revenue split and device usage charts from the same report endpoints. No invented figures. */
export function AdminAnalytics({ token, digits, timezone }: Props) {
  const r = useRange(timezone)
  const state = useLoad<{ daily: ApiDailyRow[]; devices: ApiDeviceReportRow[] } | null>(async () => {
    if (!r.valid) return null
    const [daily, devices] = await Promise.all([getDailyReport(token, r.rangeFrom, r.rangeTo), getDeviceReport(token, r.rangeFrom, r.rangeTo)])
    return { daily, devices }
  }, [token, r.rangeFrom, r.rangeTo])
  const d = state.data
  return <div className="admin-page-content">
    <PageHeader title="التحليلات" description="رسوم من بيانات الفترة الفعلية: الإيراد اليومي مقسومًا ألعاب ومنتجات، واستخدام الأجهزة." />
    {r.picker}
    <Status loading={state.loading} error={state.error} />
    {d && (d.daily.length === 0 && d.devices.length === 0 ? <p>لا توجد بيانات في الفترة.</p> : <>
      <h2>الإيراد اليومي (ألعاب / منتجات)</h2>
      <div style={{ height: 260 }}><ResponsiveContainer width="100%" height="100%"><BarChart data={d.daily}><CartesianGrid strokeDasharray="3 3" /><XAxis dataKey="date" tick={axisTick} tickFormatter={(v) => dayLabel(String(v), digits)} /><YAxis tick={axisTick} /><Tooltip {...tooltipStyle} /><Bar dataKey="gamingRevenue" name="ألعاب" stackId="a" fill="var(--brand-green)" /><Bar dataKey="productRevenue" name="منتجات" stackId="a" fill="var(--brand-gold)" /></BarChart></ResponsiveContainer></div>
      <h2>ساعات استخدام الأجهزة</h2>
      <div style={{ height: 260 }}><ResponsiveContainer width="100%" height="100%"><BarChart data={d.devices}><CartesianGrid strokeDasharray="3 3" /><XAxis dataKey="name" tick={axisTick} /><YAxis tick={axisTick} /><Tooltip {...tooltipStyle} formatter={(v) => formatDigits(String(v), digits)} /><Bar dataKey="hours" name="الساعات" fill="var(--brand-gold)" /></BarChart></ResponsiveContainer></div>
    </>)}
  </div>
}
