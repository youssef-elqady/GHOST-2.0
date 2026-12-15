'use client'

import { AdminBusinessDay } from '@/components/admin-business-day'
import Link from 'next/link'
import { useEffect, useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { Status, useLoad, when } from '@/components/admin-common'
import { DateField } from '@/components/date-field'
import { reconciliation } from '@/lib/reconciliation'
import { cashCategoryLabel, cashReasonLabel, cashDirectionLabel, cashTypeLabel } from '@/lib/labels'
import { PageHeader } from '@/components/ui/page-header'
import { formatCurrency, formatDigits, zonedMidnight, type DigitMode } from '@/lib/admin-format'
import { getAttendanceShifts } from '@/lib/api-attendance'
import { formatDuration, hoursByStaff, shiftMs, type ShiftSpan } from '@/lib/work-hours'
import { getShift, getShiftCash, listShifts, type ApiCashSummary, type ApiPaged, type ApiShift } from '@/lib/ghost-api'
import { pageCount } from '@/lib/pagination'
import styles from '@/components/admin-shifts.module.css'
import list from '@/components/admin-row-list.module.css'
import { Badge } from '@/components/ui/badge'
import { Empty } from '@/components/ui/empty'

const PAGE_SIZE = 25
/** Start of a calendar day (YYYY-MM-DD) on the venue's clock, not the browser's. */
const dayStart = (d: string, timezone: string) => { if (!d) return undefined; const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day, timezone).toISOString() }
const dayAfter = (d: string, timezone: string) => { if (!d) return undefined; const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day + 1, timezone).toISOString() }
/** The per-shift attendance report is capped at 62 days; a bounded period inside that is read in one request. */
const MAX_FAST_DAYS = 62
/** Every shift opened in the period, all pages, so the per-employee totals do not depend on the page being shown. */
async function allShifts(token: string, from?: string, to?: string) {
  const out: ApiShift[] = []
  for (let page = 1; page <= 50; page++) {
    const r = await listShifts(token, { from, to, page, pageSize: 100 })
    out.push(...r.items)
    if (out.length >= r.totalCount || r.items.length === 0) break
  }
  return out
}
const statusLabel = (s: string) => s === 'Open' ? 'مفتوحة' : s === 'Closed' ? 'مغلقة' : s

type Props = { token: string; digits: DigitMode; timezone: string }

/** Shifts list (mode "shifts") or closed-shift cash reconciliation list (mode "cash"). Real data from GET /api/shifts. */
export function AdminShiftList({ token, digits, timezone, mode }: Props & { mode: 'shifts' | 'cash' }) {
  const [page, setPage] = useState(1)
  const [status, setStatus] = useState(mode === 'cash' ? 'Closed' : '')
  const [fromDay, setFromDay] = useState('')
  const [toDay, setToDay] = useState('')
  const fromIso = dayStart(fromDay, timezone)
  const toIso = dayAfter(toDay, timezone)
  const validPeriod = !fromDay || !toDay || fromDay <= toDay
  const hours = useLoad<ShiftSpan[]>(() => {
    if (mode !== 'shifts' || !validPeriod) return Promise.resolve([])
    if (fromIso && toIso && Date.parse(toIso) - Date.parse(fromIso) <= MAX_FAST_DAYS * 86_400_000) return getAttendanceShifts(token, { from: fromIso, to: toIso })
    return allShifts(token, fromIso, toIso)
  }, [token, mode, fromIso, toIso, validPeriod])
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => { const t = setInterval(() => setNow(Date.now()), 60_000); return () => clearInterval(t) }, [])
  const staffHours = hoursByStaff(hours.data ?? [], now)
  const state = useLoad<ApiPaged<ApiShift>>(() => listShifts(token, { status: status || undefined, from: validPeriod ? fromIso : undefined, to: validPeriod ? toIso : undefined, page, pageSize: PAGE_SIZE }), [token, page, status, fromIso, toIso, validPeriod])
  const items = state.data?.items ?? []
  const pages = state.data ? pageCount(state.data.totalCount, state.data.pageSize, items.length) : 1
  const title = mode === 'cash' ? 'مطابقة الخزينة' : 'الشيفتات'
  const description = mode === 'cash' ? 'المتوقع مقابل المعدود لكل شيفت مغلق.' : 'سجل الشيفتات والخزينة: نقدية الفتح والعد والفرق وحركات كل شيفت.'
  return <div className="admin-page-content">
    <PageHeader title={title} description={description} />
    <p className="subheading">{mode === 'cash' ? <>تفاصيل الشيفت وحركاته في <Link href="/admin/shifts">صفحة الشيفتات</Link>.</> : <>الأشخاص وساعات العمل وأيامه في <Link href="/admin/attendance">الحضور وساعات العمل</Link>، وملخص المبيعات في <Link href="/admin/reports">التقارير</Link>.</>}</p>
    {mode === 'shifts' && <div className="admin-table-tools admin-filter-bar">
      <AdminBusinessDay token={token} />
      <div className="admin-filter-group">
      <label className="admin-filter">الحالة<select value={status} onChange={(e) => { setPage(1); setStatus(e.target.value) }} aria-label="تصفية حسب الحالة"><option value="">الكل</option><option value="Open">مفتوحة</option><option value="Closed">مغلقة</option></select></label>
      <DateField label="من" ariaLabel="من تاريخ" value={fromDay} timezone={timezone} digits={digits} onChange={(v) => { setPage(1); setFromDay(v) }} />
      <DateField label="إلى" ariaLabel="إلى تاريخ" value={toDay} timezone={timezone} digits={digits} onChange={(v) => { setPage(1); setToDay(v) }} />
      <button type="button" className="admin-secondary-button" onClick={() => { setPage(1); setFromDay(''); setToDay('') }}>كل الفترة</button>
      {!validPeriod && <span role="alert">اختر فترة صحيحة.</span>}
      </div>
    </div>}
    {mode === 'shifts' && staffHours.length > 0 && <div className="admin-table-scroll" data-testid="staff-hours"><table className="admin-data-table">
      <caption className={styles.caption}>ساعات العمل لكل موظف في الفترة المحددة</caption>
      <thead><tr><th scope="col">الموظف</th><th scope="col">عدد الشيفتات</th><th scope="col">إجمالي ساعات العمل</th></tr></thead>
      <tbody>{staffHours.map((h) => <tr key={h.staffUserId}><td>{h.staffName}</td><td className="admin-mono">{formatDigits(String(h.shifts), digits)}</td><td className="admin-mono" data-testid="staff-hours-total">{<bdi dir="rtl">{formatDigits(formatDuration(h.ms), digits)}</bdi>}{h.hasOpenShift && <small> (تشمل شيفتًا جاريًا حتى الآن)</small>}</td></tr>)}</tbody>
    </table></div>}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <p>لا توجد شيفتات مطابقة.</p>}
    {items.length > 0 && <div className="admin-table-scroll admin-table-scroll--spaced"><table className="admin-data-table">
      <caption className={styles.caption}>الشيفتات في الفترة المحددة</caption>
      <thead><tr><th scope="col">الموظف</th><th scope="col">الفتح</th><th scope="col">الإغلاق</th><th scope="col">الحالة</th>{mode === 'shifts' && <th scope="col">مدة العمل</th>}<th scope="col">نقدية الفتح</th><th scope="col">المتوقع</th><th scope="col">المعدود</th><th scope="col">الفرق</th><th scope="col">المطابقة</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
      <tbody>{items.map((s) => <tr key={s.id}>
        <td>{s.staffName ?? '—'}</td><td>{when(s.openedAt, timezone)}</td><td>{when(s.closedAt, timezone)}</td><td>{statusLabel(s.status)}</td>
        {mode === 'shifts' && <td className="admin-mono" data-testid="shift-duration">{<bdi dir="rtl">{formatDigits(formatDuration(shiftMs(s, now)), digits)}</bdi>}{s.closedAt === null && <small> (جارية)</small>}</td>}
        <td className="admin-mono">{s.openingCash === null ? '—' : formatCurrency(s.openingCash, digits)}</td><td className="admin-mono">{s.expectedCash === null ? '—' : formatCurrency(s.expectedCash, digits)}</td>
        <td className="admin-mono">{s.actualCash === null ? '—' : formatCurrency(s.actualCash, digits)}</td>
        <td className="admin-mono" data-testid="cash-difference">{s.cashDifference === null ? '—' : formatCurrency(s.cashDifference, digits)}</td>
        <td data-testid="cash-match">{(() => { const r = reconciliation(s.cashDifference); return r ? <b className={r.ok ? styles.ok : styles.bad}>{r.label}</b> : '—' })()}</td>
        <td><Link prefetch={false} href={`/admin/shifts/${s.id}`}>التفاصيل</Link></td>
      </tr>)}</tbody>
    </table></div>}
    {state.data && <nav aria-label="الصفحات" className={list.pager}><button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button> <span>{formatDigits(`${page} / ${pages}`, digits)}</span> <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button></nav>}
  </div>
}

/** One shift with its cash drawer ledger. Read only: GET /api/shifts/{id} and GET /api/shifts/{id}/cash. */
export function AdminShiftDetail({ token, digits, timezone, shiftId }: Props & { shiftId: string }) {
  const state = useLoad<{ shift: ApiShift; cash: ApiCashSummary }>(async () => {
    const [shift, cash] = await Promise.all([getShift(token, shiftId), getShiftCash(token, shiftId)])
    return { shift, cash }
  }, [token, shiftId])
  const shift = state.data?.shift
  const cash = state.data?.cash
  return <div className="admin-page-content">
    <PageHeader title="تفاصيل الشيفت" description="بيانات الشيفت وحركات الخزينة." />
    <Link href="/admin/shifts" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الشيفتات</Link>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {shift && cash && <>
      <dl className={styles.figures}>
        <div><dt>الموظف</dt><dd>{shift.staffName ?? '—'}</dd></div>
        <div><dt>الحالة</dt><dd><Badge tone={shift.status === 'Open' ? 'info' : 'success'} dot>{statusLabel(shift.status)}</Badge></dd></div>
        <div><dt>الفتح</dt><dd>{when(shift.openedAt, timezone)}</dd></div>
        <div><dt>الإغلاق</dt><dd>{when(shift.closedAt, timezone)}</dd></div>
        <div><dt>نقدية الفتح</dt><dd className="admin-mono">{shift.openingCash === null ? '—' : formatCurrency(shift.openingCash, digits)}</dd></div>
        <div><dt>إجمالي الداخل</dt><dd className="admin-mono">{formatCurrency(cash.totalIn, digits)}</dd></div>
        <div><dt>إجمالي الخارج</dt><dd className="admin-mono">{formatCurrency(cash.totalOut, digits)}</dd></div>
        {cash.outByType?.length > 0 && <div><dt>الخارج بالتفصيل</dt><dd data-testid="cash-out-by-type">{cash.outByType.map((t) => `${cashTypeLabel(t.type)} ${formatCurrency(t.amount, digits)}`).join(' · ')}</dd></div>}
        <div><dt>المتوقع</dt><dd className="admin-mono">{cash.expectedCash === null ? '—' : formatCurrency(cash.expectedCash, digits)}</dd></div>
        <div><dt>المعدود</dt><dd className="admin-mono">{shift.actualCash === null ? '—' : formatCurrency(shift.actualCash, digits)}</dd></div>
        <div><dt>الفرق</dt><dd className="admin-mono">{shift.cashDifference === null ? '—' : formatCurrency(shift.cashDifference, digits)}</dd></div>
        {shift.cashDifference !== null && <div><dt>المطابقة</dt><dd data-testid="cash-match">{reconciliation(shift.cashDifference)?.label}</dd></div>}
        {shift.closingReason && <div><dt>سبب الإغلاق</dt><dd>{shift.closingReason}</dd></div>}
      </dl>
      {/* Two numbers that read like a pair and are not one: the opening cash has its own row above, so it is not in the
          total in, and saying so here is cheaper than a cashier adding them up and wondering. */}
      <p className={styles.note} data-testid="shift-total-in-note">«إجمالي الداخل» مش شامل صف نقدية الفتح، لأنه معروض لوحده فوق.</p>
      <section className={`ui-card ui-card--padded ${styles.card}`}>
        <div className={styles.head}><h2>حركات الخزينة</h2><span>{cash.entries.length} حركة</span></div>
        {cash.entries.length === 0 ? <Empty title="لا توجد حركات على الخزينة." /> : <div className="admin-table-scroll"><table className="admin-data-table">
          <thead><tr><th scope="col">الوقت</th><th scope="col">النوع</th><th scope="col">الاتجاه</th><th scope="col">المبلغ</th><th scope="col">التصنيف</th><th scope="col">السبب</th></tr></thead>
          <tbody>{cash.entries.map((e) => <tr key={e.id}><td className={styles.num}>{when(e.createdAt, timezone)}</td><td>{cashTypeLabel(e.type)}</td><td>{cashDirectionLabel(e.direction)}</td><td className={`admin-mono ${styles.num}`}>{formatCurrency(e.amount, digits)}</td><td>{cashCategoryLabel(e.category)}</td><td>{cashReasonLabel(e.reason)}</td></tr>)}</tbody>
        </table></div>}
      </section>
    </>}
  </div>
}
