'use client'

import Link from 'next/link'
import { useEffect, useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { getShift, getShiftCash, listShifts, type ApiCashSummary, type ApiPaged, type ApiShift } from '@/lib/ghost-api'

const PAGE_SIZE = 25
const when = (iso: string | null, timezone: string) => iso ? new Intl.DateTimeFormat('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short', timeZone: timezone }).format(new Date(iso)) : '—'
const statusLabel = (s: string) => s === 'Open' ? 'مفتوحة' : s === 'Closed' ? 'مغلقة' : s

type Props = { token: string; digits: DigitMode; timezone: string }

function useLoad<T>(load: () => Promise<T>, deps: unknown[]) {
  const key = JSON.stringify(deps)
  const [done, setDone] = useState<{ key: string; data?: T; error?: string }>({ key: '' })
  useEffect(() => {
    let live = true
    load().then((data) => { if (live) setDone({ key, data }) }, (e) => { if (live) setDone({ key, error: e instanceof Error ? e.message : 'تعذر التحميل.' }) })
    return () => { live = false }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key])
  const loading = done.key !== key
  return { data: loading ? undefined : done.data, error: loading ? undefined : done.error, loading }
}

function Status({ loading, error }: { loading: boolean; error?: string }) {
  if (loading) return <p aria-live="polite">جارٍ التحميل…</p>
  if (error) return <p role="alert" className="admin-login-error">{error}</p>
  return null
}

/** Shifts list (mode "shifts") or closed-shift cash reconciliation list (mode "cash"). Real data from GET /api/shifts. */
export function AdminShiftList({ token, digits, timezone, mode }: Props & { mode: 'shifts' | 'cash' }) {
  const [page, setPage] = useState(1)
  const [status, setStatus] = useState(mode === 'cash' ? 'Closed' : '')
  const state = useLoad<ApiPaged<ApiShift>>(() => listShifts(token, { status: status || undefined, page, pageSize: PAGE_SIZE }), [token, page, status])
  const items = state.data?.items ?? []
  const pages = state.data ? Math.max(1, Math.ceil(state.data.totalCount / state.data.pageSize)) : 1
  const title = mode === 'cash' ? 'مطابقة الخزينة' : 'الشيفتات'
  const description = mode === 'cash' ? 'المتوقع مقابل المعدود لكل شيفت مغلق، من الخادم مباشرة.' : 'كل الشيفتات المسجلة مع حالتها ونقدية الفتح والإغلاق.'
  return <div className="admin-page-content">
    <PageHeader title={title} description={description} />
    {mode === 'shifts' && <label>الحالة <select value={status} onChange={(e) => { setPage(1); setStatus(e.target.value) }} aria-label="تصفية حسب الحالة"><option value="">الكل</option><option value="Open">مفتوحة</option><option value="Closed">مغلقة</option></select></label>}
    <Status loading={state.loading} error={state.error} />
    {!state.loading && !state.error && items.length === 0 && <p>لا توجد شيفتات مطابقة.</p>}
    {items.length > 0 && <div className="admin-table-scroll"><table className="admin-data-table">
      <thead><tr><th scope="col">الموظف</th><th scope="col">الفتح</th><th scope="col">الإغلاق</th><th scope="col">الحالة</th><th scope="col">نقدية الفتح</th><th scope="col">المتوقع</th><th scope="col">المعدود</th><th scope="col">الفرق</th><th scope="col" /></tr></thead>
      <tbody>{items.map((s) => <tr key={s.id}>
        <td>{s.staffName ?? '—'}</td><td>{when(s.openedAt, timezone)}</td><td>{when(s.closedAt, timezone)}</td><td>{statusLabel(s.status)}</td>
        <td className="admin-mono">{formatCurrency(s.openingCash, digits)}</td><td className="admin-mono">{formatCurrency(s.expectedCash, digits)}</td>
        <td className="admin-mono">{s.actualCash === null ? '—' : formatCurrency(s.actualCash, digits)}</td>
        <td className="admin-mono" data-testid="cash-difference">{s.cashDifference === null ? '—' : formatCurrency(s.cashDifference, digits)}</td>
        <td><Link href={`/admin/shifts/${s.id}`}>التفاصيل</Link></td>
      </tr>)}</tbody>
    </table></div>}
    {state.data && <nav aria-label="الصفحات"><button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button> <span>{formatDigits(`${page} / ${pages}`, digits)}</span> <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button></nav>}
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
    <PageHeader title="تفاصيل الشيفت" description="بيانات الشيفت ودفتر الخزينة من الخادم." />
    <Link href="/admin/shifts" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الشيفتات</Link>
    <Status loading={state.loading} error={state.error} />
    {shift && cash && <>
      <dl>
        <div><dt>الموظف</dt><dd>{shift.staffName ?? '—'}</dd></div>
        <div><dt>الحالة</dt><dd>{statusLabel(shift.status)}</dd></div>
        <div><dt>الفتح</dt><dd>{when(shift.openedAt, timezone)}</dd></div>
        <div><dt>الإغلاق</dt><dd>{when(shift.closedAt, timezone)}</dd></div>
        <div><dt>نقدية الفتح</dt><dd className="admin-mono">{formatCurrency(shift.openingCash, digits)}</dd></div>
        <div><dt>إجمالي الداخل</dt><dd className="admin-mono">{formatCurrency(cash.totalIn, digits)}</dd></div>
        <div><dt>إجمالي الخارج</dt><dd className="admin-mono">{formatCurrency(cash.totalOut, digits)}</dd></div>
        <div><dt>المتوقع</dt><dd className="admin-mono">{formatCurrency(cash.expectedCash, digits)}</dd></div>
        <div><dt>المعدود</dt><dd className="admin-mono">{shift.actualCash === null ? '—' : formatCurrency(shift.actualCash, digits)}</dd></div>
        <div><dt>الفرق</dt><dd className="admin-mono">{shift.cashDifference === null ? '—' : formatCurrency(shift.cashDifference, digits)}</dd></div>
        {shift.closingReason && <div><dt>سبب الإغلاق</dt><dd>{shift.closingReason}</dd></div>}
      </dl>
      <h3>حركات الخزينة</h3>
      {cash.entries.length === 0 ? <p>لا توجد حركات على الخزينة.</p> : <div className="admin-table-scroll"><table className="admin-data-table">
        <thead><tr><th scope="col">الوقت</th><th scope="col">النوع</th><th scope="col">الاتجاه</th><th scope="col">المبلغ</th><th scope="col">التصنيف</th><th scope="col">السبب</th></tr></thead>
        <tbody>{cash.entries.map((e) => <tr key={e.id}><td>{when(e.createdAt, timezone)}</td><td>{e.type}</td><td>{e.direction}</td><td className="admin-mono">{formatCurrency(e.amount, digits)}</td><td>{e.category ?? '—'}</td><td>{e.reason ?? '—'}</td></tr>)}</tbody>
      </table></div>}
    </>}
  </div>
}
