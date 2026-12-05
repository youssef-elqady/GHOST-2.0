'use client'

import { useEffect, useState } from 'react'
import { Status, useLoad } from '@/components/admin-common'
import { createWithdrawalCategory, getWithdrawalsByCategory, listWithdrawalCategories, renameWithdrawalCategory, setWithdrawalCategoryActive } from '@/lib/ghost-api'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { sumMoney } from '@/lib/money-sum'

type Props = { token: string; digits: DigitMode; from: string; to: string }

/**
 * The labels money is taken out of the drawer under (كهربا، إيجار، أولادي...). The admin defines them here, and the
 * period total under each label is what tells him where the money went. A label is stopped, never deleted, so a month
 * already recorded keeps its name.
 */
export function AdminWithdrawalLabels({ token, digits, from, to }: Props) {
  const m = (v: number) => formatCurrency(v, digits)
  const [reload, setReload] = useState(0)
  const [name, setName] = useState('')
  const [editing, setEditing] = useState<{ id: string; name: string } | null>(null)
  const [msg, setMsg] = useState<{ ok: boolean; text: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const categories = useLoad(() => listWithdrawalCategories(token, true), [token, reload])
  const totals = useLoad(() => getWithdrawalsByCategory(token, `${from}T00:00:00`, `${to}T23:59:59`), [token, from, to, reload])

  const run = async (action: () => Promise<unknown>, okText: string) => {
    if (busy) return
    setBusy(true); setMsg(null)
    try { await action(); setMsg({ ok: true, text: okText }); setReload((r) => r + 1); setName(''); setEditing(null) }
    catch (e) { setMsg({ ok: false, text: e instanceof Error ? e.message : 'تعذر الحفظ.' }) }
    finally { setBusy(false) }
  }

  return <section className="ui-card ui-card--padded" data-testid="withdrawal-labels">
    <h2>بنود السحوبات</h2>
    <p className="subheading">البنود اللي الفلوس بتتسحب تحتها من الدرج. الموظف بيختار من البنود دي، والإجمالي تحت كل بند بيبان تحت.</p>
    <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'flex-end', marginTop: 8 }}>
      <label>بند جديد<input value={name} onChange={(e) => setName(e.target.value)} maxLength={50} data-testid="withdrawal-label-name" /></label>
      <button type="button" className="admin-primary-button" disabled={busy || name.trim() === ''} onClick={() => void run(() => createWithdrawalCategory(token, name.trim()), 'اتضاف البند.')} data-testid="withdrawal-label-add">إضافة بند</button>
    </div>
    <Status loading={categories.loading} error={categories.error} errorDetails={categories.errorDetails} />
    {(categories.data ?? []).length > 0 && <ul aria-label="بنود السحوبات" style={{ listStyle: 'none', padding: 0, marginTop: 12 }}>
      {(categories.data ?? []).map((c) => <li key={c.id} className="invoice-row" style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
        {editing?.id === c.id
          ? <>
              <input value={editing.name} maxLength={50} onChange={(e) => setEditing({ id: c.id, name: e.target.value })} aria-label={`اسم البند ${c.name}`} />
              <button type="button" className="admin-primary-button" disabled={busy || editing.name.trim() === ''} onClick={() => void run(() => renameWithdrawalCategory(token, c.id, editing.name.trim()), 'اتعدل اسم البند.')}>حفظ</button>
              <button type="button" className="admin-secondary-button" onClick={() => setEditing(null)}>إلغاء</button>
            </>
          : <>
              <strong>{c.name}</strong>
              {!c.isActive && <small>موقوف</small>}
              <button type="button" className="admin-secondary-button" onClick={() => setEditing({ id: c.id, name: c.name })}>تعديل الاسم</button>
              <button type="button" className="admin-secondary-button" disabled={busy} onClick={() => void run(() => setWithdrawalCategoryActive(token, c.id, !c.isActive), c.isActive ? 'اتوقف البند.' : 'اتفعّل البند.')}>{c.isActive ? 'إيقاف' : 'تفعيل'}</button>
            </>}
      </li>)}
    </ul>}
    {msg && <p role={msg.ok ? 'status' : 'alert'} data-testid="withdrawal-label-msg">{msg.text}</p>}
    <h3 style={{ marginTop: 16 }}>إجمالي السحوبات بالبند في الفترة</h3>
    <Status loading={totals.loading} error={totals.error} errorDetails={totals.errorDetails} />
    {(totals.data ?? []).length === 0
      ? <p className="subheading">مفيش سحوبات مسجلة في الفترة دي.</p>
      : <table className="admin-data-table" data-testid="withdrawal-totals">
          <thead><tr><th scope="col">البند</th><th scope="col">عدد المرات</th><th scope="col">الإجمالي</th></tr></thead>
          <tbody>
            {(totals.data ?? []).map((t) => <tr key={t.category}><td>{t.category === 'Advance' ? 'سلف' : t.category === 'Other' ? 'سحب آخر' : t.category}</td><td className="admin-mono">{t.count}</td><td className="admin-mono">{m(t.total)}</td></tr>)}
            <tr><th scope="row">الإجمالي</th><td /><td className="admin-mono">{m(sumMoney((totals.data ?? []).map((t) => t.total)))}</td></tr>
          </tbody>
        </table>}
  </section>
}
