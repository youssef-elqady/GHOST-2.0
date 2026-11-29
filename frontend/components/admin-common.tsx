'use client'

import { useEffect, useState } from 'react'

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
  const [done, setDone] = useState<{ key: string; data?: T; error?: string }>({ key: '' })
  useEffect(() => {
    let live = true
    load().then((data) => { if (live) setDone({ key, data }) }, (e) => { if (live) setDone({ key, error: e instanceof Error ? e.message : 'تعذر التحميل.' }) })
    return () => { live = false }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key])
  const loading = done.key !== key
  return { data: loading ? undefined : done.data, error: loading ? undefined : done.error, loading }
}

export function Status({ loading, error }: { loading: boolean; error?: string }) {
  if (loading) return <p aria-live="polite">جارٍ التحميل…</p>
  if (error) return <p role="alert" className="admin-login-error">{error}</p>
  return null
}

