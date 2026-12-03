'use client'

import { useEffect, useState } from 'react'
import { getSession, type ApiSessionDetail } from '@/lib/ghost-api'

const nf = new Intl.NumberFormat('ar-EG-u-nu-latn', { maximumFractionDigits: 2 })
export const formatMoney = (v: number) => `${nf.format(v)} ج.م`
export function formatElapsed(totalSeconds: number) {
  const s = Math.max(0, Math.floor(totalSeconds))
  const p = (n: number) => String(n).padStart(2, '0')
  return `${p(Math.floor(s / 3600))}:${p(Math.floor((s % 3600) / 60))}:${p(s % 60)}`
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
  const [detail, setDetail] = useState<ApiSessionDetail | null>(null)
  useEffect(() => {
    if (!sessionId) return
    let cancelled = false
    getSession(token, sessionId).then((d) => { if (!cancelled) setDetail(d) }).catch(() => undefined)
    return () => { cancelled = true }
  }, [token, sessionId, refreshKey])
  return detail
}

/** Live elapsed time and running cost. Ticks once per second on the client; one request per session. */
export function LiveTimer({ token, sessionId, paused = false, compact = false, refreshKey = 0 }: { token: string; sessionId: string | null; paused?: boolean; compact?: boolean; refreshKey?: number }) {
  const detail = useSessionDetail(token, sessionId, refreshKey)
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (paused) return
    const t = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(t)
  }, [paused])
  if (!detail) return null
  const { seconds, cost } = computeUsage(detail, now)
  const limitSeconds = detail.timeLimitMinutes ? detail.timeLimitMinutes * 60 : null
  const remaining = limitSeconds !== null ? limitSeconds - seconds : null
  return (
    <span className={`live-timer ${compact ? 'is-compact' : ''}`} dir="ltr">
      <b>{formatElapsed(seconds)}</b>
      <small>{formatMoney(cost)}{paused ? ' · متوقفة' : ''}</small>
      {remaining !== null && remaining > 600 && <small dir="rtl">المتبقي {formatElapsed(remaining)}</small>}
      {remaining !== null && remaining > 300 && remaining <= 600 && <small dir="rtl" style={{ color: '#b45309' }}>قرب يخلص: المتبقي {formatElapsed(remaining)}</small>}
      {remaining !== null && remaining > 0 && remaining <= 300 && <small dir="rtl" style={{ color: '#dc2626', fontWeight: 700 }}>باقي {formatElapsed(remaining)} — اسأل اللاعب: يزود وقت ولا يقفل؟</small>}
      {remaining !== null && remaining <= 0 && <small dir="rtl" style={{ color: '#dc2626', fontWeight: 700 }}>خلص الوقت — الوقت الزيادة بيتحسب بالسعر العادي</small>}
    </span>
  )
}
