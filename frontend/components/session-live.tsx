'use client'

import { useEffect, useState } from 'react'
import { getSession, type ApiSessionDetail } from '@/lib/ghost-api'

import { formatMoney } from '@/lib/money'
import { formatSpan } from '@/lib/span'
export { formatMoney }
/** An elapsed length of play, in the product's one time shape (owner, 4 Dec 2026): "5 س 12 د", never a bare "02:13". */
export function formatElapsed(totalSeconds: number) {
  return formatSpan(totalSeconds)
}

/** Seconds actually played and the running cost estimate (rate x played time; the server computes the final bill). */
export function computeUsage(detail: ApiSessionDetail, nowMs: number) {
  let seconds = 0
  let cost = 0
  for (const seg of detail.segments) {
    const end = seg.endedAt ? Date.parse(seg.endedAt) : nowMs
    let played = Math.max(0, end - Date.parse(seg.startedAt))
    for (const p of seg.pauses) {
      const pe = p.endedAt ? Date.parse(p.endedAt) : Math.min(nowMs, end)
      played -= Math.max(0, pe - Date.parse(p.startedAt))
    }
    played = Math.max(0, played) / 1000
    seconds += played
    cost += (played / 3600) * seg.appliedHourlyRate
  }
  return { seconds, cost }
}

export function useSessionDetail(token: string, sessionId: string | null, refreshKey = 0) {
  return useSessionDetailState(token, sessionId, refreshKey).detail
}

/** The same detail plus whether the last read failed, for screens that must say so instead of showing nothing. */
export function useSessionDetailState(token: string, sessionId: string | null, refreshKey = 0) {
  const [detail, setDetail] = useState<ApiSessionDetail | null>(null)
  const [failed, setFailed] = useState(false)
  useEffect(() => {
    if (!sessionId) return
    let cancelled = false
    getSession(token, sessionId)
      .then((d) => { if (!cancelled) { setDetail(d); setFailed(false) } })
      .catch(() => { if (!cancelled) setFailed(true) })
    return () => { cancelled = true }
  }, [token, sessionId, refreshKey])
  return { detail, failed }
}

/** Live elapsed time and running cost. Ticks once per second on the client; one request per session. */
export function LiveTimer({ token, sessionId, paused = false, compact = false, refreshKey = 0 }: { token: string; sessionId: string | null; paused?: boolean; compact?: boolean; refreshKey?: number }) {
  const [retry, setRetry] = useState(0)
  const { detail, failed } = useSessionDetailState(token, sessionId, refreshKey + retry)
  const [now, setNow] = useState(() => Date.now())
  // Keeps ticking while paused too: the chosen time is a wall-clock limit and the server closes the session at it.
  useEffect(() => {
    const t = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(t)
  }, [])
  // A failed detail used to show nothing at all, so the cashier saw a session with no clock (reviewer #2, 4 Dec 2026).
  if (!detail) return failed && sessionId
    ? <small dir="rtl" role="status" data-testid="live-timer-retry">تعذر قراءة وقت الجلسة الآن. <button type="button" className="link-button" onClick={() => setRetry((n) => n + 1)}>إعادة المحاولة</button></small>
    : null
  const { seconds, cost } = computeUsage(detail, now)
  const limitSeconds = detail.timeLimitMinutes ? detail.timeLimitMinutes * 60 : null
  // The limit is measured from the session start on the wall clock (pauses are not deducted), which is also the moment
  // the server now closes the session; showing played time here made the countdown run late after a pause.
  const remaining = limitSeconds !== null ? Math.max(0, Math.ceil(limitSeconds - (now - Date.parse(detail.startedAt)) / 1000)) : null
  return (
    /* Right-to-left, not left-to-right: the figure is "51 د 01 ث", and in an LTR box the bidi algorithm
       puts each unit before its number ("د 51 ث 1"), which reads as one second and fifty-one minutes
       (owner's screenshot, 5 Dec 2026). The المتبقي line below was always RTL, which is why it was right. */
    <span className={`live-timer ${compact ? 'is-compact' : ''}`} dir="rtl">
      <b>{formatElapsed(seconds)}</b>
      <small>{formatMoney(cost)}{paused ? ' · متوقفة' : ''}</small>
      {remaining !== null && remaining > 600 && <small dir="rtl">المتبقي {formatElapsed(remaining)}</small>}
      {remaining !== null && remaining > 300 && remaining <= 600 && <small dir="rtl" style={{ color: '#b45309' }}>قرب يخلص: المتبقي {formatElapsed(remaining)}</small>}
      {remaining !== null && remaining > 0 && remaining <= 300 && <small dir="rtl" style={{ color: '#dc2626', fontWeight: 700 }}>باقي {formatElapsed(remaining)} — اسأل اللاعب: يزود وقت ولا يقفل؟</small>}
      {remaining !== null && remaining <= 0 && <small dir="rtl" style={{ color: '#dc2626', fontWeight: 700 }}>خلص الوقت — الجلسة بتتقفل لوحدها على الميعاد</small>}
    </span>
  )
}
