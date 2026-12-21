'use client'

import Link from 'next/link'
import { useRouter } from 'next/navigation'
import { useEffect, useRef, useState } from 'react'
import { Plus, X } from 'lucide-react'

import { MAX_TABS, nextTabs, tabAfterClose, type AdminTab } from '@/lib/admin-tabs-state'

/** One open admin page. Tabs are the admin's own: staff screens never render this bar. */
export type { AdminTab }

const STORAGE_KEY = 'ghost-admin-tabs'
/** The tab a plain navigation replaces: the page he is on becomes the page he asked for, in the same place. */
const ACTIVE_KEY = 'ghost-admin-tabs-active'
/** Set by the + menu only, and read once: this page opens as an extra tab instead of taking the active one's place. */
const NEW_KEY = 'ghost-admin-tabs-new'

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

function readMark(key: string): string | null {
  try {
    return window.sessionStorage.getItem(key)
  } catch {
    return null
  }
}

function writeMark(key: string, value: string | null) {
  try {
    if (value === null) window.sessionStorage.removeItem(key)
    else window.sessionStorage.setItem(key, value)
  } catch {
    /* same: the marks are an optimisation, the strip still works without them */
  }
}

/**
 * The admin's open pages. Tabs inside the app, admin only (Youssef, 4 Dec 2026).
 *
 * Owner (12 Dec 2026): a page opens in the tab he is already on, and a new tab appears only when he presses + and picks
 * the page himself. So a plain navigation rewrites the active tab instead of appending one, and the + menu is the only
 * thing that grows the strip. A page that is already open in another tab is switched to, never opened twice.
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
    const wanted = readMark(NEW_KEY)
    writeMark(NEW_KEY, null) // one navigation can use the mark, whether it matched or not
    const next = nextTabs({ stored, current, label, opened: wanted === current, active: readMark(ACTIVE_KEY) })
    // The stored tabs live in localStorage, which the server render cannot read, so hydrating them in an effect is the
    // only correct place. Left as a suppression rather than a behaviour change on the navigation strip (21 Dec 2026).
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setTabs(next)
    writeTabs(next)
    writeMark(ACTIVE_KEY, current)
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
    const { tabs: next, fallback } = tabAfterClose(tabs, href)
    setTabs(next)
    writeTabs(next)
    if (href !== current) return
    writeMark(ACTIVE_KEY, fallback)
    router.push(fallback ?? '/admin')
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
        {pages.map((p) => <Link key={p.href} href={p.href} role="menuitem" prefetch={false} onClick={() => {
          // The one way to add a tab. A page already open is switched to by the effect above, not opened twice.
          if (p.href !== current) writeMark(NEW_KEY, p.href)
          setMenu(false)
        }}>{p.label}</Link>)}
      </div>}
    </div>
  </div>
}
