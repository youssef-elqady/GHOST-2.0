'use client'

import { useEffect, useState } from 'react'
import { rawErrorDetails } from '@/lib/error-details'
import { formatDayTime } from '@/lib/dates'
import { ErrorDetails } from '@/components/error-details'
import { Alert } from '@/components/ui/alert'

// One moment shape for every table and row (owner, 4 Dec 2026): "4 ديسمبر 2026، 5:01 ص". It used to be a numeric
// day/month/year, which bidi reorders, so the same cell could be read as 2026/12/04 or 04/12/2026.
export const when = (iso: string | null, timezone: string) => (iso ? formatDayTime(iso, timezone) : '—')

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

export function Status({ loading, error, errorDetails, skeleton = 'rows' }: { loading: boolean; error?: string; errorDetails?: string; skeleton?: 'rows' | 'stats' }) {
  if (loading) return <div data-testid="loading-skeleton"><p aria-live="polite">جارٍ التحميل…</p>
    {skeleton === 'stats'
      // The placeholder sits in the same grid the real cards land in, so the page does not draw three loose bars first.
      ? <div className="ov-stats skeleton-stats" aria-hidden="true">{[0, 1, 2, 3, 4].map((i) => <div className="ui-card ui-card--padded ov-stat" key={i}><span className="skeleton-line skeleton-line--label" /><span className="skeleton-line skeleton-line--value" /><span className="skeleton-line skeleton-line--note" /></div>)}</div>
      : <div className="skeleton-rows" aria-hidden="true"><span /><span /><span /></div>}
  </div>
  if (error) return <Alert variant="warning"><div>{error}<ErrorDetails text={errorDetails} /></div></Alert>
  return null
}

