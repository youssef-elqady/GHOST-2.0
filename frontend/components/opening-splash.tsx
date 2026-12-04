'use client'

import { useEffect, useRef, useState } from 'react'
import {
  SPLASH_AUDIO_CEILING_MS, SPLASH_AUDIO_SRC, SPLASH_AUDIO_VOLUME, SPLASH_BASMALA, SPLASH_BRAND, SPLASH_DUA_LEAD, SPLASH_DUA_REST, SPLASH_SEEN_KEY, SPLASH_SHOW_MS,
  SPLASH_AYAH_END, SPLASH_VERSE_LINE1, SPLASH_VERSE_LINE2, SPLASH_VERSE_SOURCE, shouldShowSplash,
} from '@/lib/opening-splash'

// Shown once when a GHOST window opens. It sits on top of the app, which keeps loading underneath, so it can never
// delay or block it: it ends by itself after a fixed time, or on any click, tap or key. Any failure means "no splash".
export function OpeningSplash() {
  const [open, setOpen] = useState(false)
  const audioRef = useRef<HTMLAudioElement | null>(null)

  useEffect(() => {
    let hide: ReturnType<typeof setTimeout> | undefined
    const stop = () => setOpen(false)
    const show = setTimeout(() => {
      try {
        const seen = window.sessionStorage.getItem(SPLASH_SEEN_KEY)
        if (!shouldShowSplash(seen, navigator.webdriver === true)) return
        window.sessionStorage.setItem(SPLASH_SEEN_KEY, '1')
        setOpen(true)
        // Silent path first: this timer closes the screen unless sound really starts.
        hide = setTimeout(stop, SPLASH_SHOW_MS)
        try {
          const audio = new Audio(SPLASH_AUDIO_SRC)
          audioRef.current = audio
          audio.volume = SPLASH_AUDIO_VOLUME
          audio.addEventListener('playing', () => {
            clearTimeout(hide)
            hide = setTimeout(stop, SPLASH_AUDIO_CEILING_MS)
          })
          audio.addEventListener('ended', stop)
          audio.play().catch(() => { /* blocked or missing: the short timer closes the screen */ })
        } catch { /* no audio support: same */ }
      } catch { /* storage unavailable: the app simply opens */ }
    }, 0)
    return () => { clearTimeout(show); clearTimeout(hide) }
  }, [])

  // Whatever closes the screen (timer, end of clip, click, key) also silences it.
  useEffect(() => {
    if (open) return
    try { audioRef.current?.pause() } catch { /* ignore */ }
  }, [open])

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
          <p className="opening-splash__verse">{SPLASH_VERSE_LINE1} <span className="opening-splash__ayah-end">{SPLASH_AYAH_END}</span></p>
          <p className="opening-splash__verse">{SPLASH_VERSE_LINE2}</p>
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
