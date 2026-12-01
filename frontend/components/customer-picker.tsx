'use client'

import { useEffect, useId, useMemo, useState } from 'react'
import { createCustomer, listCustomers, type Customer } from '@/lib/api-v2'
import { filterCustomers, foldName } from '@/lib/customer-search'
import { rawErrorDetails } from '@/lib/error-details'

/** Pick an existing customer from the list, or add a new one once. Debts then add up on the same person. */
export function CustomerPicker({ token, value, onChange, label = 'اسم العميل', required = false }: { token: string; value: Customer | null; onChange: (c: Customer | null) => void; label?: string; required?: boolean }) {
  const id = useId()
  const [all, setAll] = useState<Customer[] | null>(null)
  const [query, setQuery] = useState('')
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [loadError, setLoadError] = useState('')
  useEffect(() => {
    let live = true
    listCustomers(token).then((l) => { if (live) setAll(l) }, (e) => { if (live) setLoadError(e instanceof Error ? e.message : 'تعذر تحميل العملاء.') })
    return () => { live = false }
  }, [token])
  const matches = useMemo(() => filterCustomers(all ?? [], query).slice(0, 8), [all, query])
  const exact = useMemo(() => (all ?? []).some((c) => foldName(c.name) === foldName(query)), [all, query])
  const canAdd = query.trim().length > 0 && query.trim().length <= 100 && !exact

  async function add() {
    if (busy || !canAdd) return
    setBusy(true); setError('')
    try {
      const c = await createCustomer(token, { name: query.trim() })
      setAll((l) => (l && l.some((x) => x.id === c.id) ? l : [...(l ?? []), c]))
      onChange(c); setQuery(''); setOpen(false)
    } catch (e) { setError(`${e instanceof Error ? e.message : 'تعذر إضافة العميل.'}`); void rawErrorDetails(e) }
    finally { setBusy(false) }
  }

  if (value) return <div className="customer-picker"><span className="customer-picker-label">{label}</span><div className="customer-picked"><strong>{value.name}</strong><button type="button" className="link-button" onClick={() => onChange(null)}>تغيير</button></div></div>
  return (
    <div className="customer-picker">
      <label htmlFor={id}>{label}{required ? ' (مطلوب)' : ' (اختياري)'}</label>
      <input id={id} role="combobox" aria-expanded={open} aria-controls={`${id}-list`} autoComplete="off" value={query} placeholder="اختر أو اكتب اسمًا جديدًا" onFocus={() => setOpen(true)} onChange={(e) => { setQuery(e.target.value); setOpen(true) }} onKeyDown={(e) => { if (e.key === 'Escape') setOpen(false) }} />
      {loadError && <p className="admin-login-error" role="alert">{loadError}</p>}
      {open && <ul id={`${id}-list`} role="listbox" className="customer-list">
        {matches.map((c) => <li key={c.id} role="option" aria-selected="false"><button type="button" onClick={() => { onChange(c); setQuery(''); setOpen(false) }}>{c.name}</button></li>)}
        {all !== null && matches.length === 0 && !canAdd && <li className="customer-empty">لا يوجد عملاء بعد</li>}
        {canAdd && <li role="option" aria-selected="false"><button type="button" className="customer-add" disabled={busy} onClick={() => void add()}>{busy ? 'جارٍ الإضافة…' : `+ عميل جديد: ${query.trim()}`}</button></li>}
      </ul>}
      {error && <p className="admin-login-error" role="alert">{error}</p>}
    </div>
  )
}
