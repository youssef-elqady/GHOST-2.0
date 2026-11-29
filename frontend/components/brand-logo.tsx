'use client'

import { useState } from 'react'
import { GhostMark } from '@/components/ghost-mark'

const SOURCES = ['/brand/logo.svg', '/brand/logo.png']

/** The venue logo. Uses public/brand/logo.svg or logo.png when present, otherwise the built-in ghost mark. */
export function BrandLogo({ size = 26 }: { size?: number }) {
  const [attempt, setAttempt] = useState(0)
  if (attempt >= SOURCES.length) return <GhostMark size={size} />
  // eslint-disable-next-line @next/next/no-img-element
  return <img src={SOURCES[attempt]} alt="GHOST" height={size} style={{ height: size, width: 'auto', maxWidth: size * 3, objectFit: 'contain' }} onError={() => setAttempt((a) => a + 1)} />
}
