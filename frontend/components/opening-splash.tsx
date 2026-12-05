'use client'

import { useEffect, useRef, useState } from 'react'
import {
  SPLASH_AUDIO_CEILING_MS, SPLASH_AUDIO_SRC, SPLASH_AUDIO_VOLUME, SPLASH_BASMALA, SPLASH_BRAND, SPLASH_DUA_LEAD, SPLASH_DUA_REST, SPLASH_SHOW_MS,
  SPLASH_AYAH_END, SPLASH_VERSE_LINE1, SPLASH_VERSE_LINE2, SPLASH_VERSE_SOURCE, claimAudioFromStorage, hasAudioOutput,
} from '@/lib/opening-splash'

type Shell = { claimOpeningAudio?: () => Promise<boolean> }

// Only one window recites. The desktop shell decides in its main process (its windows do not share storage);
// a plain browser decides through localStorage. If neither can answer, this window plays.
async function mayPlay(): Promise<boolean> {
  try {
    const devices = navigator.mediaDevices?.enumerateDevices ? await navigator.mediaDevices.enumerateDevices() : null
    if (!hasAudioOutput(devices)) return false // no speakers: the short silent path, not a null-sink recitation
  } catch { /* cannot list devices: try to play */ }
  try {
    const shell = (window as unknown as { ghostDesktop?: Shell }).ghostDesktop
    if (shell?.claimOpeningAudio) return await shell.claimOpeningAudio()
  } catch { /* fall through to the storage claim */ }
  try { return claimAudioFromStorage(window.localStorage, Date.now()) } catch { return true }
}

// Shown once when a GHOST window opens. It sits on top of the app, which keeps loading underneath, so it can never
// delay or block it: it ends by itself after a fixed time, or on any click, tap or key. Any failure means "no splash".
export function OpeningSplash() {
  // The overlay is in the server HTML and a head script decides before first paint whether it shows (data-splash on <html>).
  // So it starts "open" here to match that markup, and drops itself at once when this launch is not meant to show it.
  const [open, setOpen] = useState(true)
  const audioRef = useRef<HTMLAudioElement | null>(null)
  const openRef = useRef(false)
  useEffect(() => { openRef.current = open }, [open])

  useEffect(() => {
    let hide: ReturnType<typeof setTimeout> | undefined
    const stop = () => setOpen(false)
    if (document.documentElement.getAttribute('data-splash') !== 'on') { const off = setTimeout(stop, 0); return () => clearTimeout(off) }
    // Silent path first: this timer closes the screen unless sound really starts.
    hide = setTimeout(stop, SPLASH_SHOW_MS)
    openRef.current = true
    void mayPlay().then((ok) => {
      if (!ok || !openRef.current) return // another window has the sound, no speakers, or this screen already closed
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
    })
    return () => { clearTimeout(hide) }
  }, [])

  // Whatever closes the screen (timer, end of clip, click, key) also silences it.
  useEffect(() => {
    if (open) return
    document.documentElement.removeAttribute('data-splash')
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
