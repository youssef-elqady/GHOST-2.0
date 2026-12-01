'use client'

import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import { BellRing } from 'lucide-react'
import { ALARM_STORAGE_KEY, acknowledge, alarmMessage, dueAlarms, loadPlans, prune, savePlans, type AlarmPlans, type SessionLike } from '@/lib/session-alarm'

export const ALARM_PLANS_EVENT = 'ghost-alarm-plans-changed'

/** Remembers a reminder for a freshly started session. It never reaches the server and never changes billing. */
export function registerAlarm(sessionId: string, minutes: number, deviceName: string) {
  try {
    const plans = loadPlans(window.localStorage)
    plans[sessionId] = { minutes, deviceName, acknowledged: false, createdAt: Date.now() }
    savePlans(window.localStorage, plans)
    window.dispatchEvent(new Event(ALARM_PLANS_EVENT))
  } catch { /* a failed reminder must never block starting the session */ }
}

/** Soft repeating tone made in code. Every failure is swallowed so the alarm can never break a session. */
function useTone(active: boolean) {
  const ctx = useRef<AudioContext | null>(null)
  useEffect(() => {
    const unlock = () => {
      try {
        const Ctor = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext
        if (!Ctor) return
        ctx.current ??= new Ctor()
        void ctx.current.resume().catch(() => undefined)
      } catch { /* no audio available */ }
    }
    unlock()
    window.addEventListener('pointerdown', unlock); window.addEventListener('keydown', unlock)
    return () => { window.removeEventListener('pointerdown', unlock); window.removeEventListener('keydown', unlock) }
  }, [])
  useEffect(() => {
    if (!active) return
    const beep = () => {
      try {
        const c = ctx.current
        if (!c || c.state !== 'running') return
        const osc = c.createOscillator(), gain = c.createGain()
        osc.type = 'sine'; osc.frequency.value = 880
        gain.gain.setValueAtTime(0.0001, c.currentTime)
        gain.gain.exponentialRampToValueAtTime(0.25, c.currentTime + 0.05)
        gain.gain.exponentialRampToValueAtTime(0.0001, c.currentTime + 0.6)
        osc.connect(gain); gain.connect(c.destination)
        osc.start(); osc.stop(c.currentTime + 0.65)
      } catch { /* ignore */ }
    }
    beep()
    const t = setInterval(beep, 1500)
    return () => clearInterval(t)
  }, [active])
}

/** Mounted once in the staff dashboard. Shows one message listing every device whose time is up, and sounds until OK. */
function subscribe(cb: () => void) {
  window.addEventListener(ALARM_PLANS_EVENT, cb); window.addEventListener('storage', cb)
  return () => { window.removeEventListener(ALARM_PLANS_EVENT, cb); window.removeEventListener('storage', cb) }
}
function rawSnapshot() { try { return window.localStorage.getItem(ALARM_STORAGE_KEY) ?? '' } catch { return '' } }
function write(plans: AlarmPlans) { savePlans(window.localStorage, plans); window.dispatchEvent(new Event(ALARM_PLANS_EVENT)) }

/** Mounted once in the staff dashboard. Shows one message listing every device whose time is up, and sounds until OK. */
export function SessionAlarmHost({ sessions, sessionsKnown }: { sessions: SessionLike[]; sessionsKnown: boolean }) {
  const raw = useSyncExternalStore(subscribe, rawSnapshot, () => '')
  const plans = useMemo<AlarmPlans>(() => loadPlans({ getItem: () => raw || null }), [raw])
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => { const t = setInterval(() => setNow(Date.now()), 1000); return () => clearInterval(t) }, [])
  useEffect(() => {
    if (!sessionsKnown) return
    const pruned = prune(plans, sessions.filter((s) => s.status === 'Active').map((s) => s.id), Date.now())
    if (Object.keys(pruned).length !== Object.keys(plans).length) write(pruned)
  }, [plans, sessions, sessionsKnown])

  const due = dueAlarms(plans, sessions, now)
  useTone(due.length > 0)
  if (due.length === 0) return null
  return (
    <div className="modal-backdrop">
      <div className="session-modal session-alarm" role="alertdialog" aria-modal="true" aria-label="انتهى وقت جهاز" aria-live="assertive">
        <div className="session-alarm-icon"><BellRing size={28} /></div>
        <ul className="session-alarm-list">{due.map((id) => <li key={id}>{alarmMessage(plans[id].deviceName)}</li>)}</ul>
        <p className="modal-note">هذا تنبيه فقط. الجلسة والفاتورة لم يتغيرا.</p>
        <button className="primary-button" autoFocus onClick={() => write(acknowledge(plans, due))}>موافق</button>
      </div>
    </div>
  )
}
