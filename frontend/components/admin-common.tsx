'use client'

import { useEffect, useState } from 'react'
import { rawErrorDetails } from '@/lib/error-details'
import { ErrorDetails } from '@/components/error-details'
import { Alert } from '@/components/ui/alert'

const whenFormats = new Map<string, Intl.DateTimeFormat>()
// One formatter per timezone: building an Intl formatter per table cell made long lists slow.
export const when = (iso: string | null, timezone: string) => {
  if (!iso) return '—'
  let f = whenFormats.get(timezone)
  if (!f) { f = new Intl.DateTimeFormat('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short', timeZone: timezone }); whenFormats.set(timezone, f) }
  return f.format(new Date(iso))
}

export function useLoad<T>(load: () => Promise<T>, deps: unknown[]) {
  // The access token rotates every few minutes. It is not data identity: ignoring it avoids a second fetch (and a loading flash) after each refresh. Requests always use the latest token.
  const key = JSON.stringify(deps.filter((d) => !(typeof d === 'string' && d.startsWith('eyJ'))))
  const [done, setDone] = useState<{ key: string; data?: T; error?: string; errorDetails?: string }>({ key: '' })
  // Desktop: coming back to a window re-reads it, so two windows on the same screen never disagree (owner, 3 Dec 23:56).
  const [focusTick, setFocusTick] = useState(0)
  useEffect(() => {
    const bridge = (globalThis as { ghostDesktop?: { onWindowFocus?: (cb: () => void) => () => void } }).ghostDesktop
    if (!bridge?.onWindowFocus) return
    return bridge.onWindowFocus(() => setFocusTick((t) => t + 1))
  }, [])
  useEffect(() => {
    let live = true
    load().then((data) => { if (live) setDone({ key, data }) }, (e) => { if (live) setDone({ key, error: e instanceof Error ? e.message : 'تعذر التحميل.', errorDetails: rawErrorDetails(e) }) })
    return () => { live = false }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, focusTick])
  const loading = done.key !== key
  return { data: loading ? undefined : done.data, error: loading ? undefined : done.error, loading, errorDetails: loading ? undefined : done.errorDetails }
}

export function Status({ loading, error, errorDetails }: { loading: boolean; error?: string; errorDetails?: string }) {
  if (loading) return <div data-testid="loading-skeleton"><p aria-live="polite">جارٍ التحميل…</p><div className="skeleton-rows" aria-hidden="true"><span /><span /><span /></div></div>
  if (error) return <Alert variant="warning"><div>{error}<ErrorDetails text={errorDetails} /></div></Alert>
  return null
}

