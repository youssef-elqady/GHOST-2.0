'use client'

import { useEffect, useState } from 'react'

export const when = (iso: string | null, timezone: string) => iso ? new Intl.DateTimeFormat('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short', timeZone: timezone }).format(new Date(iso)) : '—'

export function useLoad<T>(load: () => Promise<T>, deps: unknown[]) {
  const key = JSON.stringify(deps)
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

