'use client'

import Link from 'next/link'
import { useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { Drawer, DrawerMore } from '@/components/drawer'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { getDevices, getSession, listSessions, type ApiDevice, type ApiPaged, type ApiSessionDetail, type ApiSessionSummary } from '@/lib/ghost-api'
import { pageCount } from '@/lib/pagination'
import styles from '@/components/admin-row-list.module.css'

const PAGE_SIZE = 25
const statusLabel = (s: string) => s === 'Active' ? 'نشطة' : s === 'Completed' ? 'مكتملة' : s === 'Cancelled' ? 'ملغاة' : '—'
const secondsBetween = (a: string, b: string) => Math.max(0, Math.round((new Date(b).getTime() - new Date(a).getTime()) / 1000))
/** A minute of play reads as a minute: seconds are kept so 40 s never shows as 0 د. */
const durationLabel = (s: number, digits: DigitMode) => formatDigits(s >= 3600 ? `${Math.floor(s / 3600)} س ${Math.floor((s % 3600) / 60)} د` : s >= 60 ? `${Math.floor(s / 60)} د ${s % 60} ث` : `${s} ث`, digits)
type Props = { token: string; digits: DigitMode; timezone: string }

export function AdminSessionList({ token, digits, timezone }: Props) {
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<ApiSessionSummary | null>(null)
  const [status, setStatus] = useState('')
  const state = useLoad<{ list: ApiPaged<ApiSessionSummary>; devices: ApiDevice[] }>(async () => {
    const [list, devices] = await Promise.all([listSessions(token, status === 'Review' ? { needsReview: true, page, pageSize: PAGE_SIZE } : { status: status || undefined, page, pageSize: PAGE_SIZE }), getDevices(token)])
    return { list, devices }
  }, [token, page, status])
  const items = state.data?.list.items ?? []
  const names = new Map((state.data?.devices ?? []).map((d) => [d.id, d.name]))
  const pages = state.data ? pageCount(state.data.list.totalCount, state.data.list.pageSize) : 1
  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader title="الجلسات" description="كل الجلسات." />
    <div className={styles.toolbar}>
      <label className={styles.filter}>الحالة <select value={status} onChange={(e) => { setPage(1); setStatus(e.target.value) }} aria-label="تصفية حسب الحالة"><option value="">الكل</option><option value="Active">نشطة</option><option value="Review">بانتظار اعتماد المدير</option><option value="Completed">مكتملة</option><option value="Cancelled">ملغاة</option></select></label>
    </div>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <Empty title="لا توجد جلسات مطابقة" description="غيّر الحالة لعرض جلسات أخرى." />}
    {items.length > 0 && <div className={`calm-session-list ${styles.list}`}>
      <div className={styles.head}><span>الجهاز أو وقت البدء</span><span>الحالة</span><span>الفاتورة أو المدة</span><span /></div>
      {items.map((session) => <article className={`calm-device-row ${styles.row}`} key={session.id}>
        <strong className={styles.name} title={session.currentDeviceId ? names.get(session.currentDeviceId) ?? 'جهاز محذوف' : `جلسة ${when(session.startedAt, timezone)}`}>{session.currentDeviceId ? names.get(session.currentDeviceId) ?? 'جهاز محذوف' : `جلسة ${when(session.startedAt, timezone)}`}</strong>
        <span className={styles.statusCell}><Badge tone={session.isVoided || session.status === 'Cancelled' ? 'danger' : session.needsReview || !['Active', 'Completed'].includes(session.status) ? 'warning' : 'success'}>{session.isVoided ? 'ملغاة إداريًا' : session.needsReview ? 'بانتظار اعتماد المدير' : statusLabel(session.status)}</Badge></span>
        <span className={styles.num}>{session.invoiceTotal != null ? formatCurrency(session.invoiceTotal, digits) : session.endedAt ? durationLabel(secondsBetween(session.startedAt, session.endedAt), digits) : session.status === 'Active' ? 'جارية' : '—'}</span>
        <span className={styles.action}><Button variant="secondary" size="sm" onClick={() => setSelected(session)}>تفاصيل</Button></span>
      </article>)}
    </div>}
    {selected && <Drawer title="تفاصيل الجلسة" onClose={() => setSelected(null)}>
      <dl className="calm-detail-list">
        <div><dt>الحالة</dt><dd>{statusLabel(selected.status)}{selected.isVoided ? ' · ملغاة إداريًا' : ''}{selected.needsReview ? ' · بانتظار اعتماد المدير' : ''}</dd></div>
        <div><dt>البداية</dt><dd>{when(selected.startedAt, timezone)}</dd></div>
        {selected.endedAt && <div><dt>المدة الكلية</dt><dd>{durationLabel(secondsBetween(selected.startedAt, selected.endedAt), digits)}</dd></div>}
        <div><dt>النهاية</dt><dd>{when(selected.endedAt ?? null, timezone)}</dd></div>
        <div><dt>الجهاز</dt><dd>{selected.currentDeviceId ? names.get(selected.currentDeviceId) ?? 'جهاز محذوف' : '—'}</dd></div>
        {(selected.invoiceId || selected.invoiceNumber) && <div><dt>الفاتورة</dt><dd><bdi>{formatDigits(selected.invoiceNumber ?? '—', digits)}</bdi>{selected.invoiceTotal != null && <> · {formatCurrency(selected.invoiceTotal, digits)}</>}</dd></div>}
        {selected.invoiceId && <div><dt>سجل الفاتورة</dt><dd><Link prefetch={false} href={`/admin/sales/${selected.invoiceId}`}>فتح الفاتورة</Link></dd></div>}
      </dl>
      <DrawerMore><p>عدد المقاطع: {formatDigits(selected.segmentCount, digits)}</p>{selected.cancelledAt && <p>وقت الإلغاء: {when(selected.cancelledAt, timezone)}</p>}<p>{selected.isVoided ? 'أُلغيت الجلسة إداريًا.' : selected.isInvoiced ? 'صدرت فاتورة لهذه الجلسة.' : 'تفاصيل الفاتورة غير معروضة هنا.'}</p><Link prefetch={false} href={`/admin/sessions/${selected.id}`}>المقاطع والإيقافات المؤقتة</Link></DrawerMore>
    </Drawer>}
    {state.data && <nav aria-label="الصفحات" className={styles.pager}><button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button> <span>{formatDigits(`${page} / ${pages}`, digits)}</span> <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button></nav>}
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
        <p><strong>{formatDigits(String(i + 1), digits)}.</strong> {names.get(g.deviceId) ?? 'جهاز محذوف'} · {g.playType === 'Single' ? 'فردي' : g.playType === 'Multi' ? 'متعدد' : g.playType === 'Movie' ? 'فيلم' : '—'} · {formatCurrency(g.appliedHourlyRate, digits)} / ساعة · {when(g.startedAt, timezone)} → {when(g.endedAt, timezone)}</p>
        {g.pauses.length > 0 && <ul>{g.pauses.map((p, j) => <li key={j}>إيقاف مؤقت: {when(p.startedAt, timezone)} → {when(p.endedAt, timezone)}{p.reason ? ` · ${p.reason}` : ''}</li>)}</ul>}
      </div>)}
    </>}
  </div>
}
