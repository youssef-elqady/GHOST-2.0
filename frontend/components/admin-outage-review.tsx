'use client'

import Link from 'next/link'
import { useCallback, useEffect, useState } from 'react'
import { formatCurrency } from '@/lib/admin-format'
import { Alert } from '@/components/ui/alert'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { acknowledgeOutage, approveOutage, getCurrentShift, getOutageNotices, getOutageReview, type ApiOutageItem, type ApiOutageNotice } from '@/lib/ghost-api'
import { formatDayTime } from '@/lib/dates'

function toLocalInput(iso: string) {
  const d = new Date(iso)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** Admin review of sessions that were running during a power cut. Renders nothing when there is nothing to review. */
export function AdminOutageReview({ token, timezone }: { token: string; timezone: string }) {
  const [items, setItems] = useState<ApiOutageItem[]>([])
  const [notices, setNotices] = useState<ApiOutageNotice[]>([])
  const [shiftId, setShiftId] = useState<string | null>(null)
  const [ends, setEnds] = useState<Record<string, string>>({})
  const [reasons, setReasons] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState<string | null>(null)
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      const [list, shift, noticeList] = await Promise.all([getOutageReview(token), getCurrentShift(token), getOutageNotices(token)])
      setItems(list)
      setNotices(noticeList)
      setShiftId(shift && shift.status === 'Open' ? shift.id : null)
      setEnds((prev) => {
        const next = { ...prev }
        for (const item of list) next[item.sessionId] ??= toLocalInput(item.outageStartedAt)
        return next
      })
    } catch (e) {
      setError(e instanceof Error ? e.message : 'تعذر تحميل مراجعة انقطاع الكهرباء.')
    }
  }, [token])

  useEffect(() => {
    const timer = setTimeout(() => { void load() }, 0)
    return () => clearTimeout(timer)
  }, [load])

  // An outage review left open on the desk went stale: it now refreshes when the window regains focus and every 45 seconds
  // (reviewer #2, 4 Dec 2026), so a new outage shows up without a manual reload.
  useEffect(() => {
    const onFocus = () => { void load() }
    window.addEventListener('focus', onFocus)
    const every = setInterval(() => { void load() }, 45_000)
    return () => { window.removeEventListener('focus', onFocus); clearInterval(every) }
  }, [load])

  if (items.length === 0 && notices.length === 0 && !error) return null

  async function seen(sessionId: string) {
    setBusy(sessionId); setError(null); setErrorDetails(undefined)
    try { await acknowledgeOutage(token, sessionId); await load() } catch (e) { setError(e instanceof Error ? e.message : 'تعذر تسجيل الاطلاع.'); setErrorDetails(rawErrorDetails(e)) } finally { setBusy(null) }
  }

  async function approve(item: ApiOutageItem) {
    if (!shiftId) { setError('افتح شيفت أولًا لاعتماد الجلسة.'); return }
    const value = ends[item.sessionId]
    if (!value) { setError('حدد وقت النهاية الفعلي.'); return }
    const reason = (reasons[item.sessionId] ?? '').trim()
    if (reason.length < 3) { setError('اكتب سبب تحديد وقت النهاية (إجباري).'); return }
    setBusy(item.sessionId); setError(null); setErrorDetails(undefined)
    try {
      const result = await approveOutage(token, item.sessionId, shiftId, new Date(value).toISOString(), reason)
      toast.success(`تم اعتماد الجلسة. الإجمالي ${formatCurrency(result.totalAmount)}`)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'تعذر الاعتماد.'); setErrorDetails(rawErrorDetails(e))
    } finally { setBusy(null) }
  }

  const when = (iso: string) => formatDayTime(iso, timezone)
  return (
    <section id="outage-notices" aria-label="مراجعة انقطاع الكهرباء" style={{ margin: '0 0 16px' }} data-testid="outage-review">
      {items.length > 0 && <Alert variant="warning">
        <strong>جلسات بانتظار اعتمادك بعد انقطاع الكهرباء.</strong> وقت الانقطاع غير محسوب على العميل. لا يمكن إنهاء الجلسة ولا إصدار فاتورة لها قبل أن تحدد وقت نهايتها وتكتب السبب. الوقت المقترح هو آخر لحظة سجّلها النظام قبل الانقطاع، ويمكنك تغييره.
      </Alert>}
      {items.length === 0 && notices.length > 0 && (
        <Alert variant="info"><strong>توقف النظام أثناء جلسة.</strong> أُغلقت الجلسات التالية تلقائيًا عند آخر لحظة سجّلها النظام، ووقت الانقطاع غير محسوب على العميل. لا يلزم أي إجراء، وهذا للاطلاع فقط. يظل الإشعار ظاهرًا حتى تضغط «تم الاطلاع».</Alert>
      )}
      {notices.map((n) => (
        <div id={`outage-${n.sessionId}`} key={n.sessionId} className="admin-table-card ui-card" style={{ marginTop: 10 }} data-testid="outage-notice">
          <h3>{n.deviceName ?? 'جهاز'}</h3>
          <p style={{ margin: '0 0 10px', opacity: 0.8 }}>بدأت {when(n.startedAt)} · أُغلقت تلقائيًا {when(n.outageStartedAt)} · عودة النظام {when(n.outageEndedAt)} · المبلغ {formatCurrency(n.totalAmount)}</p>
          <Link href={`/admin/sessions/${n.sessionId}`} className="admin-secondary-button" style={{ marginInlineEnd: 10 }}>تفاصيل الجلسة</Link>
          <button type="button" className="admin-secondary-button" disabled={busy === n.sessionId} onClick={() => void seen(n.sessionId)}>تم الاطلاع</button>
        </div>
      ))}
      {error && <Alert variant="warning"><div>{error}<ErrorDetails text={errorDetails} /></div></Alert>}
      {items.map((item) => (
        <div key={item.sessionId} className="admin-table-card ui-card" style={{ marginTop: 10 }}>
          <h3>{item.deviceName ?? 'جهاز'}</h3>
          <p style={{ margin: '0 0 10px', opacity: 0.8 }}>بدأت {when(item.startedAt)} · آخر لحظة مسجّلة {when(item.outageStartedAt)} · عودة النظام {when(item.outageEndedAt)}</p>
          <div className="admin-form-grid">
            <label>وقت النهاية الفعلي
              <input type="datetime-local" value={ends[item.sessionId] ?? ''} onChange={(e) => setEnds((p) => ({ ...p, [item.sessionId]: e.target.value }))} />
            </label>
            <label>السبب (إجباري)
              <input type="text" value={reasons[item.sessionId] ?? ''} onChange={(e) => setReasons((p) => ({ ...p, [item.sessionId]: e.target.value }))} maxLength={300} placeholder="مثال: انقطاع الكهرباء وقت الذروة" />
            </label>
          </div>
          <button type="button" className="admin-primary-button" style={{ marginTop: 10 }} disabled={busy === item.sessionId || !shiftId} onClick={() => void approve(item)}>اعتماد وإنهاء الجلسة</button>
        </div>
      ))}
      {!shiftId && items.length > 0 && <p>لا توجد شيفت مفتوحة حاليًا، ولا يمكن الاعتماد إلا أثناء شيفت مفتوحة.</p>}
    </section>
  )
}
