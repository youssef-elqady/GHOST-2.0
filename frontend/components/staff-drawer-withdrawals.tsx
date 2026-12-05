'use client'

import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { parseMoney, formatMoney as money } from '@/lib/money'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { cashCategoryLabel } from '@/lib/labels'
import { listMyWithdrawals, listWithdrawalCategories, recordAdvance, recordLabeledWithdrawal, recordVenuePurchase, type ApiDrawerWithdrawal, type ApiWithdrawalCategory } from '@/lib/ghost-api'
import { formatDayTime, VENUE_TZ } from '@/lib/dates'

const time = (iso: string) => formatDayTime(iso, VENUE_TZ)
// A withdrawal the drawer recorded from a cash category (a worker withdrawal, a debt payment) shows its Arabic label, never
// the raw enum name on an Arabic screen (close-shift screenshot, zzz).
const kindLabel = (e: ApiDrawerWithdrawal) => e.type === 'Withdrawal' ? (e.category === 'Other' ? 'سحب آخر' : e.category === 'Advance' ? 'سلفة' : (e.category ? cashCategoryLabel(e.category) : 'سحب')) : 'مشتريات للمكان'

/**
 * Cash taken from the drawer during the open shift: an advance for the staff member, or a purchase for the venue with a note.
 * These lower the cash the shift is expected to hold, so closing without them counted is not a shortage. The screen never
 * shows the drawer balance or any total, only what this person entered.
 */
export function StaffDrawerWithdrawals({ token, shiftId }: { token: string; shiftId: string }) {
  const [kind, setKind] = useState<'advance' | 'purchase' | 'labeled'>('purchase')
  const [labels, setLabels] = useState<ApiWithdrawalCategory[]>([])
  const [label, setLabel] = useState('')
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const [entries, setEntries] = useState<ApiDrawerWithdrawal[]>([])
  const keyRef = useRef(crypto.randomUUID())
  // The key identifies this one entry (reviewer #2, 4 Dec 2026): amount, kind, label or note changing makes it a different
  // entry, so it gets a new key. Leaving the form alone and retrying keeps the key, so a lost response is not recorded twice.
  useEffect(() => { keyRef.current = crypto.randomUUID() }, [kind, label, amount, note])
  const value = parseMoney(amount)
  const valid = amount.trim() !== '' && Number.isFinite(value) && value > 0
  const needsNote = kind === 'purchase'
  const needsLabel = kind === 'labeled'
  useEffect(() => { listWithdrawalCategories(token).then((rows) => { setLabels(rows); setLabel((current) => current || rows[0]?.name || '') }, () => setLabels([])) }, [token])

  const load = useCallback(() => { listMyWithdrawals(token, shiftId).then(setEntries, () => setEntries([])) }, [token, shiftId])
  useEffect(() => { load() }, [load])

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy || !valid) return
    if (needsNote && note.trim() === '') { setError('اكتب ما الذي تم شراؤه.'); return }
    if (needsLabel && label === '') { setError('اختر البند.'); return }
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      if (kind === 'advance') await recordAdvance(token, shiftId, value, note.trim() || 'سلفة', keyRef.current)
      else if (kind === 'labeled') await recordLabeledWithdrawal(token, shiftId, value, label, note.trim(), keyRef.current)
      else await recordVenuePurchase(token, shiftId, value, note.trim(), keyRef.current)
      keyRef.current = crypto.randomUUID()
      toast.success(kind === 'advance' ? 'تم تسجيل السلفة.' : kind === 'labeled' ? 'تم تسجيل السحب.' : 'تم تسجيل المشتريات.')
      setAmount(''); setNote('')
      load()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'تعذر تسجيل العملية.'); setErrorDetails(rawErrorDetails(e))
    } finally { setBusy(false) }
  }

  return <section className="panel" aria-label="سحب من الدرج" data-testid="drawer-withdrawals">
    <div className="panel-heading"><div><h2>سحب من الدرج</h2><p>سجّل أي مبلغ أخذته من الدرج أثناء الشيفت، سلفة لك أو مشتريات للمكان. يُحسب عند إغلاق الشيفت.</p></div></div>
    <form className="app-form" onSubmit={submit}>
      <label>النوع<select value={kind} onChange={(e) => { setKind(e.target.value as 'advance' | 'purchase' | 'labeled'); setError('') }} aria-label="نوع السحب"><option value="purchase">مشتريات للمكان</option><option value="advance">سلفة لي</option>{labels.length > 0 && <option value="labeled">سحب ببند</option>}</select></label>
      {needsLabel && <label>البند<select value={label} onChange={(e) => setLabel(e.target.value)} aria-label="بند السحب">{labels.map((l) => <option key={l.id} value={l.name}>{l.name}</option>)}</select></label>}
      <label>المبلغ (ج.م)<input inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} dir="ltr" aria-label="مبلغ السحب" /></label>
      {amount.trim() !== '' && !valid && <p role="alert" className="app-form-error app-form-wide">اكتب المبلغ بالأرقام.</p>}
      <label>{needsNote ? 'ما الذي تم شراؤه؟' : needsLabel ? 'ملاحظة (اختياري)' : 'ملاحظة (اختياري)'}<input maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} aria-label="ملاحظة السحب" /></label>
      <div className="app-form-actions app-form-wide">
        <button type="submit" disabled={busy || !valid}>{busy ? 'جارٍ الحفظ…' : 'تسجيل'}</button>
        {!busy && !valid && <p className="app-form-note">اكتب مبلغ أكبر من صفر عشان التسجيل يتفعّل.</p>}
      </div>
    </form>
    {error && <p role="alert" className="subheading">{error}<ErrorDetails text={errorDetails} /></p>}
    {entries.length > 0 && <ul aria-label="ما سجلته في هذا الشيفت">
      {entries.map((e) => <li key={e.id} className="withdrawal-row"><span><strong>{kindLabel(e)}</strong> · {money(e.amount)}</span><small>{e.reason && e.reason !== 'سلفة' ? `${e.reason} · ` : ''}{time(e.createdAt)}</small></li>)}
    </ul>}
  </section>
}
