'use client'

import { useEffect, useState } from 'react'
import {
  SPLASH_BASMALA, SPLASH_BRAND, SPLASH_DUA_LEAD, SPLASH_DUA_REST, SPLASH_SEEN_KEY, SPLASH_SHOW_MS,
  SPLASH_VERSE, SPLASH_VERSE_SOURCE, shouldShowSplash,
} from '@/lib/opening-splash'

// Shown once when a GHOST window opens. It sits on top of the app, which keeps loading underneath, so it can never
// delay or block it: it ends by itself after a fixed time, or on any click, tap or key. Any failure means "no splash".
export function OpeningSplash() {
  const [open, setOpen] = useState(false)

  useEffect(() => {
    let hide: ReturnType<typeof setTimeout> | undefined
    const show = setTimeout(() => {
      try {
        const seen = window.sessionStorage.getItem(SPLASH_SEEN_KEY)
        if (!shouldShowSplash(seen, navigator.webdriver === true)) return
        window.sessionStorage.setItem(SPLASH_SEEN_KEY, '1')
        setOpen(true)
        hide = setTimeout(() => setOpen(false), SPLASH_SHOW_MS)
      } catch { /* storage unavailable: the app simply opens */ }
    }, 0)
    return () => { clearTimeout(show); if (hide) clearTimeout(hide) }
  }, [])

  useEffect(() => {
    if (!open) return
    const close = () => setOpen(false)
    window.addEventListener('keydown', close)
    return () => window.removeEventListener('keydown', close)
  }, [open])

  if (!open) return null
  return (
    <div className="opening-splash" role="dialog" aria-label="بسم الله الرحمن الرحيم" dir="rtl" onClick={() => setOpen(false)}>
      <div className="opening-splash__card">
        <p className="opening-splash__basmala">{SPLASH_BASMALA}</p>
        <div className="opening-splash__verse-block">
          <p className="opening-splash__verse">{SPLASH_VERSE}</p>
          <p className="opening-splash__source">{SPLASH_VERSE_SOURCE}</p>
        </div>
        <div className="opening-splash__dua-block">
          <hr className="opening-splash__rule" />
          <p className="opening-splash__dua">{SPLASH_DUA_LEAD}</p>
          <p className="opening-splash__dua-rest">{SPLASH_DUA_REST}</p>
        </div>
        <p className="opening-splash__brand" dir="ltr">{SPLASH_BRAND}</p>
      </div>
    </div>
  )
}
