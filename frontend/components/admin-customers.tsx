'use client'

import { useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { Status, useLoad } from '@/components/admin-common'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { listCustomers, setCustomerActive, updateCustomer, type Customer } from '@/lib/api-v2'

/** The people list: edit a name or phone, hide a person. Nothing is ever deleted; history stays attached. */
export function AdminCustomers({ token }: { token: string }) {
  const toast = useToast()
  const [tick, setTick] = useState(0)
  const [search, setSearch] = useState('')
  const [showInactive, setShowInactive] = useState(false)
  const list = useLoad(() => listCustomers(token, search.trim(), showInactive), [token, search, showInactive, tick])
  const [editId, setEditId] = useState('')
  const [name, setName] = useState('')
  const [phone, setPhone] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()

  const fail = (err: unknown, fallback: string) => { setError(err instanceof Error ? err.message : fallback); setErrorDetails(rawErrorDetails(err)) }

  async function save(e: FormEvent) {
    e.preventDefault()
    if (busy || !name.trim()) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await updateCustomer(token, editId, { name: name.trim(), phone: phone.trim() || null })
      toast.success('اتحفظ التعديل.')
      setEditId(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر حفظ التعديل.') }
    finally { setBusy(false) }
  }

  async function toggle(c: Customer) {
    const activate = c.isActive === false
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await setCustomerActive(token, c.id, activate); toast.success(activate ? `رجع ${c.name} للقائمة.` : `اتخفى ${c.name}. سجلته محفوظة.`); setTick((t) => t + 1) }
    catch (err) { fail(err, activate ? 'تعذر الإرجاع.' : 'تعذر الإخفاء.') }
    finally { setBusy(false) }
  }

  const rows = list.data ?? []
  return <details className="ui-card ui-card--padded ov-more" data-testid="admin-customers">
    <summary>العملاء (تعديل وإخفاء)</summary>
    <div style={{ display: 'grid', gap: 10, marginTop: 10 }}>
      {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
      <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap', alignItems: 'center' }}>
        <input placeholder="بحث بالاسم" value={search} onChange={(e) => setSearch(e.target.value)} aria-label="بحث بالاسم" />
        <label className="modal-note"><input type="checkbox" checked={showInactive} onChange={(e) => setShowInactive(e.target.checked)} /> عرض المخفي أيضًا</label>
      </div>
      <Status loading={list.loading} error={list.error} />
      {rows.length === 0 && !list.loading ? <p className="subheading">لا توجد أسماء.</p> : (
        <div className="record-table-wrap"><table className="record-table" aria-label="الأسماء">
          <thead><tr><th scope="col">الاسم</th><th scope="col">التليفون</th><th scope="col">إجراءات</th></tr></thead>
          <tbody>
          {rows.map((c) => <tr key={c.id}>
            <td><strong>{c.name}</strong></td>
            <td className="num">{c.phone ?? ''}</td>
            <td className="rec-actions">
            {editId === c.id ? (
              <form onSubmit={(e) => void save(e)}>
                <input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} aria-label="الاسم" />
                <input value={phone} maxLength={30} onChange={(e) => setPhone(e.target.value)} placeholder="تليفون (اختياري)" aria-label="التليفون" />
                <Button type="submit" disabled={busy || !name.trim()}>حفظ</Button>
                <Button type="button" variant="secondary" onClick={() => setEditId('')}>إلغاء</Button>
              </form>
            ) : <>
              <Button type="button" variant="secondary" size="sm" onClick={() => { setEditId(c.id); setName(c.name); setPhone(c.phone ?? '') }}>تعديل</Button>
              <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => void toggle(c)}>{c.isActive === false ? 'إرجاع' : 'إخفاء'}</Button>
            </>}
            </td>
          </tr>)}
          </tbody>
        </table></div>
      )}
    </div>
  </details>
}
