'use client'

import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { parseMoney, formatMoney as money } from '@/lib/money'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { listMyWithdrawals, recordAdvance, recordVenuePurchase, type ApiDrawerWithdrawal } from '@/lib/ghost-api'

const time = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short' })
const kindLabel = (e: ApiDrawerWithdrawal) => e.type === 'Withdrawal' ? (e.category === 'Other' ? 'سحب آخر' : 'سلفة') : 'مشتريات للمكان'

/**
 * Cash taken from the drawer during the open shift: an advance for the staff member, or a purchase for the venue with a note.
 * These lower the cash the shift is expected to hold, so closing without them counted is not a shortage. The screen never
 * shows the drawer balance or any total, only what this person entered.
 */
export function StaffDrawerWithdrawals({ token, shiftId }: { token: string; shiftId: string }) {
  const [kind, setKind] = useState<'advance' | 'purchase'>('purchase')
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const [entries, setEntries] = useState<ApiDrawerWithdrawal[]>([])
  const keyRef = useRef(crypto.randomUUID())
  const value = parseMoney(amount)
  const valid = amount.trim() !== '' && Number.isFinite(value) && value > 0
  const needsNote = kind === 'purchase'

  const load = useCallback(() => { listMyWithdrawals(token, shiftId).then(setEntries, () => setEntries([])) }, [token, shiftId])
  useEffect(() => { load() }, [load])

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy || !valid) return
    if (needsNote && note.trim() === '') { setError('اكتب ما الذي تم شراؤه.'); return }
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      if (kind === 'advance') await recordAdvance(token, shiftId, value, note.trim() || 'سلفة', keyRef.current)
      else await recordVenuePurchase(token, shiftId, value, note.trim(), keyRef.current)
      keyRef.current = crypto.randomUUID()
      toast.success(kind === 'advance' ? 'تم تسجيل السلفة.' : 'تم تسجيل المشتريات.')
      setAmount(''); setNote('')
      load()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'تعذر تسجيل العملية.'); setErrorDetails(rawErrorDetails(e))
    } finally { setBusy(false) }
  }

  return <section className="panel" aria-label="سحب من الدرج" data-testid="drawer-withdrawals">
    <div className="panel-heading"><div><h2>سحب من الدرج</h2><p>سجّل أي مبلغ أخذته من الدرج أثناء الشيفت، سلفة لك أو مشتريات للمكان. يُحسب عند إغلاق الشيفت.</p></div></div>
    <form onSubmit={submit}>
      <label>النوع<select value={kind} onChange={(e) => { setKind(e.target.value as 'advance' | 'purchase'); setError('') }} aria-label="نوع السحب"><option value="purchase">مشتريات للمكان</option><option value="advance">سلفة لي</option></select></label>
      <label>المبلغ (ج.م)<input inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} dir="ltr" aria-label="مبلغ السحب" /></label>
      {amount.trim() !== '' && !valid && <p role="alert" style={{ color: 'var(--danger, #c0392b)', fontSize: 12, margin: '4px 0 0' }}>اكتب المبلغ بالأرقام.</p>}
      <label>{needsNote ? 'ما الذي تم شراؤه؟' : 'ملاحظة (اختياري)'}<input maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} aria-label="ملاحظة السحب" /></label>
      <button type="submit" disabled={busy || !valid}>{busy ? 'جارٍ الحفظ…' : 'تسجيل'}</button>
    </form>
    {error && <p role="alert" className="subheading">{error}<ErrorDetails text={errorDetails} /></p>}
    {entries.length > 0 && <ul aria-label="ما سجلته في هذا الشيفت">
      {entries.map((e) => <li key={e.id} className="withdrawal-row"><span><strong>{kindLabel(e)}</strong> · {money(e.amount)}</span><small>{e.reason && e.reason !== 'سلفة' ? `${e.reason} · ` : ''}{time(e.createdAt)}</small></li>)}
    </ul>}
  </section>
}
