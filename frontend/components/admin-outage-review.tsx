'use client'

import { useCallback, useEffect, useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { approveOutage, getCurrentShift, getOutageReview, type ApiOutageItem } from '@/lib/ghost-api'

function toLocalInput(iso: string) {
  const d = new Date(iso)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** Admin review of sessions that were running during a power cut. Renders nothing when there is nothing to review. */
export function AdminOutageReview({ token }: { token: string }) {
  const [items, setItems] = useState<ApiOutageItem[]>([])
  const [shiftId, setShiftId] = useState<string | null>(null)
  const [ends, setEnds] = useState<Record<string, string>>({})
  const [reasons, setReasons] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      const [list, shift] = await Promise.all([getOutageReview(token), getCurrentShift(token)])
      setItems(list)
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

  if (items.length === 0 && !error && !message) return null

  async function approve(item: ApiOutageItem) {
    if (!shiftId) { setError('افتح وردية أولًا لاعتماد الجلسة.'); return }
    const value = ends[item.sessionId]
    if (!value) { setError('حدد وقت النهاية الفعلي.'); return }
    const reason = (reasons[item.sessionId] ?? '').trim()
    if (reason.length < 3) { setError('اكتب سبب تحديد وقت النهاية (إجباري).'); return }
    setBusy(item.sessionId); setError(null); setMessage(null)
    try {
      const result = await approveOutage(token, item.sessionId, shiftId, new Date(value).toISOString(), reason)
      setMessage(`تم اعتماد الجلسة. الإجمالي ${result.totalAmount} ج.م`)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'تعذر الاعتماد.')
    } finally { setBusy(null) }
  }

  const when = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'short', timeStyle: 'short' })
  return (
    <section aria-label="مراجعة انقطاع الكهرباء" style={{ margin: '0 0 16px' }} data-testid="outage-review">
      <Alert variant="warning">
        <strong>جلسات بانتظار اعتمادك بعد انقطاع الكهرباء.</strong> وقت الانقطاع غير محسوب على العميل. لا يمكن إنهاء الجلسة ولا إصدار فاتورة لها قبل أن تحدد وقت نهايتها وتكتب السبب. الوقت المقترح هو آخر لحظة سجّلها النظام قبل الانقطاع، ويمكنك تغييره.
      </Alert>
      {error && <Alert variant="warning">{error}</Alert>}
      {message && <Alert variant="success">{message}</Alert>}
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
      {!shiftId && items.length > 0 && <p>لا توجد وردية مفتوحة حاليًا، ولا يمكن الاعتماد إلا أثناء وردية مفتوحة.</p>}
    </section>
  )
}
