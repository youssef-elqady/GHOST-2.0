'use client'

import Link from 'next/link'
import { useRouter } from 'next/navigation'
import { useEffect, useRef, useState } from 'react'
import { Plus, X } from 'lucide-react'

/** One open admin page. Tabs are the admin's own: staff screens never render this bar. */
export type AdminTab = { href: string; label: string }

const STORAGE_KEY = 'ghost-admin-tabs'
const MAX_TABS = 10

function readTabs(): AdminTab[] {
  try {
    const raw = window.sessionStorage.getItem(STORAGE_KEY)
    if (!raw) return []
    const parsed: unknown = JSON.parse(raw)
    if (!Array.isArray(parsed)) return []
    return parsed
      .filter((t): t is AdminTab => typeof t === 'object' && t !== null && typeof (t as AdminTab).href === 'string' && typeof (t as AdminTab).label === 'string' && (t as AdminTab).href.startsWith('/admin'))
      .slice(0, MAX_TABS)
  } catch {
    return []
  }
}

function writeTabs(tabs: AdminTab[]) {
  try {
    window.sessionStorage.setItem(STORAGE_KEY, JSON.stringify(tabs))
  } catch {
    /* a private window with storage turned off keeps the tabs in memory only */
  }
}

/**
 * The admin's open pages. Every admin page he opens stays as a tab while the app runs, he can switch between them and
 * close them, and a new tab can be opened for any admin page from the + menu. Youssef, 4 Dec 2026: tabs inside the app,
 * admin only.
 */
export function AdminTabs({ current, label, pages }: { current: string; label: string; pages: AdminTab[] }) {
  const router = useRouter()
  const [tabs, setTabs] = useState<AdminTab[]>([])
  const [ready, setReady] = useState(false)
  const [menu, setMenu] = useState(false)
  const scroller = useRef<HTMLDivElement | null>(null)
  const [overflowing, setOverflowing] = useState(false)

  useEffect(() => {
    const stored = readTabs()
    const known = stored.find((t) => t.href === current)
    const next = known
      ? stored.map((t) => (t.href === current ? { href: current, label } : t))
      : [...stored, { href: current, label }].slice(-MAX_TABS)
    setTabs(next)
    writeTabs(next)
    setReady(true)
  }, [current, label])

  // The strip scrolls, and the page just opened is the last tab, at the far end: without this the active tab sat at
  // x=-50 with its close button off screen. Keep the active tab inside the strip on every change.
  useEffect(() => {
    const active = scroller.current?.querySelector('.admin-tab.is-active')
    if (active) active.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [tabs, current])

  // The strip scrolls sideways and says so with a fade whose length is measured, not chosen: it runs from the strip's
  // edge to the edge of the first tab that is wholly inside, so the cue ends exactly where a whole tab begins and no
  // fully visible tab is ever dimmed. One pass over the tabs, on mount, on resize and once the scrolling stops - never
  // per frame. The variable and the class live on this element only.
  useEffect(() => {
    const el = scroller.current
    if (!el) return
    let timer = 0
    const measure = () => {
      const strip = el.getBoundingClientRect()
      const nodes = Array.from(el.querySelectorAll<HTMLElement>('.admin-tab'))
      let left = 0, right = 0
      for (const n of nodes) {
        const b = n.getBoundingClientRect()
        if (b.left < strip.left && b.right > strip.left + 1) left = Math.round(b.right - strip.left)
        if (b.right > strip.right && b.left < strip.right - 1) right = Math.round(strip.right - b.left)
      }
      const len = left > 0 ? left : right
      el.style.setProperty('--fade-len', `${Math.min(len, 48)}px`)
      el.style.setProperty('--fade-dir', left > 0 ? 'left' : 'right')
      setOverflowing(len > 0)
    }
    const onScroll = () => { window.clearTimeout(timer); timer = window.setTimeout(measure, 120) }
    measure()
    el.addEventListener('scroll', onScroll, { passive: true })
    window.addEventListener('resize', measure)
    return () => { window.clearTimeout(timer); el.removeEventListener('scroll', onScroll); window.removeEventListener('resize', measure) }
  }, [tabs.length, current])

  function close(href: string) {
    const next = tabs.filter((t) => t.href !== href)
    setTabs(next)
    writeTabs(next)
    if (href !== current) return
    const fallback = next[next.length - 1]
    router.push(fallback ? fallback.href : '/admin')
  }

  if (!ready) return null
  return <div className="admin-tabbar" data-testid="admin-tabbar">
    <nav className={`admin-tabbar-scroll${overflowing ? ' is-overflowing' : ''}`} aria-label="الصفحات المفتوحة" ref={scroller}>
      {tabs.map((t) => <span key={t.href} className={`admin-tab ${t.href === current ? 'is-active' : ''}`} data-testid="admin-tab">
        <Link prefetch={false} href={t.href} aria-current={t.href === current ? 'page' : undefined} className="admin-tab-link">{t.label}</Link>
        {tabs.length > 1 && <button type="button" className="admin-tab-close" aria-label={`إغلاق ${t.label}`} onClick={() => close(t.href)}><X size={13} /></button>}
      </span>)}
    </nav>
    <div className="admin-tabbar-new">
      <button type="button" className="admin-icon-button" aria-label="فتح صفحة في تبويب جديد" aria-expanded={menu} onClick={() => setMenu((v) => !v)}><Plus size={16} /></button>
      {menu && <div className="admin-tab-menu" role="menu" aria-label="اختر صفحة">
        {pages.map((p) => <Link key={p.href} href={p.href} role="menuitem" prefetch={false} onClick={() => setMenu(false)}>{p.label}</Link>)}
      </div>}
    </div>
  </div>
}
