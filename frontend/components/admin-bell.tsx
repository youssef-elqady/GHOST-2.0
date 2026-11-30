'use client'

import Link from 'next/link'
import { Bell } from 'lucide-react'
import { useCallback, useEffect, useRef, useState } from 'react'
import { listAlerts, type ApiAlert } from '@/lib/ghost-api'
import { alertHref, isPersistentAlert, SEVERITY_AR, alertText } from '@/lib/alert-labels'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'

const SEEN_KEY = 'ghost-admin-alerts-seen'
const REFRESH_MS = 60_000

/** Notification bell for the Admin top bar: unread count and the latest alerts. Refreshes once a minute, only while the tab is visible. */
export function AdminBell({ token, digits }: { token: string; digits: DigitMode }) {
  const [alerts, setAlerts] = useState<ApiAlert[]>([])
  const [seenAt, setSeenAt] = useState(() => (typeof window === 'undefined' ? 0 : Number(window.localStorage.getItem(SEEN_KEY) ?? 0)))
  const [open, setOpen] = useState(false)
  const box = useRef<HTMLDivElement>(null)

  const refresh = useCallback(async () => {
    if (document.visibilityState !== 'visible') return
    try { setAlerts(await listAlerts(token)) } catch { /* keep the last list; the next minute tries again */ }
  }, [token])

  useEffect(() => {
    const first = window.setTimeout(() => void refresh(), 0)
    const timer = window.setInterval(() => void refresh(), REFRESH_MS)
    const onVisible = () => { if (document.visibilityState === 'visible') void refresh() }
    document.addEventListener('visibilitychange', onVisible)
    return () => { window.clearTimeout(first); window.clearInterval(timer); document.removeEventListener('visibilitychange', onVisible) }
  }, [refresh])

  useEffect(() => {
    if (!open) return
    const close = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', close)
    return () => document.removeEventListener('mousedown', close)
  }, [open])

  const latest = [...alerts].sort((a, b) => Number(isPersistentAlert(b)) - Number(isPersistentAlert(a)) || b.occurredAt.localeCompare(a.occurredAt)).slice(0, 8)
  const unread = alerts.filter((a) => isPersistentAlert(a) || new Date(a.occurredAt).getTime() > seenAt).length
  const toggle = () => {
    if (!open) { const now = Date.now(); window.localStorage.setItem(SEEN_KEY, String(now)); setSeenAt(now) }
    setOpen(!open)
  }
  const money = (v: number) => formatCurrency(v, digits)

  return (
    <div className="admin-bell" ref={box}>
      <button className="admin-icon-button" aria-label={unread > 0 ? `التنبيهات، ${unread} جديد` : 'التنبيهات'} aria-expanded={open} onClick={toggle} data-testid="admin-bell"><Bell />{unread > 0 && <span className="admin-bell-count" data-testid="admin-bell-count">{unread > 9 ? '9+' : unread}</span>}</button>
      {open && (
        <div className="admin-bell-panel" role="dialog" aria-label="التنبيهات">
          <strong>التنبيهات</strong>
          {latest.length === 0 ? <p>لا توجد تنبيهات.</p> : <ul>{latest.map((a, i) => (
            <li key={i}><Link href={alertHref(a)} onClick={() => setOpen(false)}><span>{alertText(a, money)}</span><small>{SEVERITY_AR[a.severity] ?? a.severity} · {new Date(a.occurredAt).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'short', timeStyle: 'short' })}</small></Link></li>
          ))}</ul>}
        </div>
      )}
    </div>
  )
}
