'use client'

import Link from 'next/link'
import { useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { getDevices, getSession, listSessions, type ApiDevice, type ApiPaged, type ApiSessionDetail, type ApiSessionSummary } from '@/lib/ghost-api'

const PAGE_SIZE = 25
const statusLabel = (s: string) => s === 'Active' ? 'نشطة' : s === 'Completed' ? 'مكتملة' : s === 'Cancelled' ? 'ملغاة' : '—'
const minutesBetween = (a: string, b: string) => Math.max(0, Math.round((new Date(b).getTime() - new Date(a).getTime()) / 60000))
const durationLabel = (m: number, digits: DigitMode) => formatDigits(m >= 60 ? `${Math.floor(m / 60)} س ${m % 60} د` : `${m} د`, digits)
type Props = { token: string; digits: DigitMode; timezone: string }

export function AdminSessionList({ token, digits, timezone }: Props) {
  const [page, setPage] = useState(1)
  const [status, setStatus] = useState('')
  const state = useLoad<{ list: ApiPaged<ApiSessionSummary>; devices: ApiDevice[] }>(async () => {
    const [list, devices] = await Promise.all([listSessions(token, status === 'Review' ? { needsReview: true, page, pageSize: PAGE_SIZE } : { status: status || undefined, page, pageSize: PAGE_SIZE }), getDevices(token)])
    return { list, devices }
  }, [token, page, status])
  const items = state.data?.list.items ?? []
  const names = new Map((state.data?.devices ?? []).map((d) => [d.id, d.name]))
  const pages = state.data ? Math.max(1, Math.ceil(state.data.list.totalCount / state.data.list.pageSize)) : 1
  return <div className="admin-page-content">
    <PageHeader title="الجلسات" description="كل الجلسات." />
    <label>الحالة <select value={status} onChange={(e) => { setPage(1); setStatus(e.target.value) }} aria-label="تصفية حسب الحالة"><option value="">الكل</option><option value="Active">نشطة</option><option value="Review">بانتظار اعتماد المدير</option><option value="Completed">مكتملة</option><option value="Cancelled">ملغاة</option></select></label>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <p>لا توجد جلسات مطابقة.</p>}
    {items.length > 0 && <div className="admin-table-scroll"><table className="admin-data-table">
      <thead><tr><th scope="col">البداية</th><th scope="col">النهاية</th><th scope="col">المدة الكلية</th><th scope="col">الجهاز الحالي</th><th scope="col">الحالة</th><th scope="col">عدد المقاطع</th><th scope="col">الفاتورة</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
      <tbody>{items.map((s) => <tr key={s.id}>
        <td>{when(s.startedAt, timezone)}</td><td>{s.endedAt ? when(s.endedAt, timezone) : '—'}</td><td>{s.endedAt ? durationLabel(minutesBetween(s.startedAt, s.endedAt), digits) : '—'}</td><td>{s.currentDeviceId ? names.get(s.currentDeviceId) ?? 'جهاز محذوف' : '—'}</td>
        <td>{statusLabel(s.status)}{s.isVoided ? ' · ملغاة إداريًا' : ''}{s.needsReview ? ' · بانتظار اعتماد المدير' : ''}</td><td>{formatDigits(String(s.segmentCount), digits)}</td>
        <td>{s.invoiceId ? <Link prefetch={false} href={`/admin/sales/${s.invoiceId}`}><bdi>{formatDigits(s.invoiceNumber ?? '', digits)}</bdi>{s.invoiceTotal != null && <> · <bdi>{formatCurrency(s.invoiceTotal, digits)}</bdi></>}</Link> : '—'}</td>
        <td><Link prefetch={false} href={`/admin/sessions/${s.id}`}>التفاصيل</Link></td>
      </tr>)}</tbody>
    </table></div>}
    {state.data && <nav aria-label="الصفحات"><button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button> <span>{formatDigits(`${page} / ${pages}`, digits)}</span> <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button></nav>}
  </div>
}

export function AdminSessionDetail({ token, digits, timezone, sessionId }: Props & { sessionId: string }) {
  const state = useLoad<{ session: ApiSessionDetail; devices: ApiDevice[] }>(async () => {
    const [session, devices] = await Promise.all([getSession(token, sessionId), getDevices(token)])
    return { session, devices }
  }, [token, sessionId])
  const s = state.data?.session
  const names = new Map((state.data?.devices ?? []).map((d) => [d.id, d.name]))
  return <div className="admin-page-content">
    <PageHeader title="تفاصيل الجلسة" description="المقاطع والإيقافات المؤقتة. السعر المعروض هو سعر الساعة وقت التشغيل." />
    <Link href="/admin/sessions" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الجلسات</Link>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {s && <>
      <dl>
        <div><dt>الحالة</dt><dd>{statusLabel(s.status)}{s.isVoided ? ' · ملغاة إداريًا' : ''}</dd></div>
        <div><dt>البداية</dt><dd>{when(s.startedAt, timezone)}</dd></div>
        {s.cancelledAt && <div><dt>وقت الإلغاء</dt><dd>{when(s.cancelledAt, timezone)}</dd></div>}
        {s.cancellationReason && <div><dt>سبب الإلغاء</dt><dd>{s.cancellationReason}</dd></div>}
      </dl>
      <h2>المقاطع</h2>
      {s.segments.map((g, i) => <div key={g.id}>
        <p><strong>{formatDigits(String(i + 1), digits)}.</strong> {names.get(g.deviceId) ?? 'جهاز محذوف'} · {g.playType === 'Single' ? 'فردي' : g.playType === 'Multi' ? 'متعدد' : '—'} · {formatCurrency(g.appliedHourlyRate, digits)} / ساعة · {when(g.startedAt, timezone)} → {when(g.endedAt, timezone)}</p>
        {g.pauses.length > 0 && <ul>{g.pauses.map((p, j) => <li key={j}>إيقاف مؤقت: {when(p.startedAt, timezone)} → {when(p.endedAt, timezone)}{p.reason ? ` · ${p.reason}` : ''}</li>)}</ul>}
      </div>)}
    </>}
  </div>
}
