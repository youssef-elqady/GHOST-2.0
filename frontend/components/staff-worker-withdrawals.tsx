'use client'

import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { listMyWorkerWithdrawals, listWorkers, recordWorkerWithdrawal, type MyWorkerWithdrawal, type Worker } from '@/lib/api-v2'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { rawErrorDetails } from '@/lib/error-details'
import { formatMoney as money, parseMoney } from '@/lib/money'
import { formatDayTime, VENUE_TZ } from '@/lib/dates'

const time = (iso: string) => formatDayTime(iso, VENUE_TZ)

/**
 * Cash a worker takes from the drawer. Each entry is recorded under the person's name and lowers the cash the shift is expected
 * to hold. Staff see only the entries of this shift: no wage, no balance, no totals per person, no drawer figures.
 */
export function StaffWorkerWithdrawals({ token, shiftId, onOpenShift }: { token: string; shiftId: string | null; onOpenShift: () => void }) {
  const [workers, setWorkers] = useState<Worker[] | null>(null)
  const [entries, setEntries] = useState<MyWorkerWithdrawal[]>([])
  const [workerId, setWorkerId] = useState('')
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const keyRef = useRef(newIdempotencyKey())
  // A different person, amount or note is a different withdrawal (reviewer #2, 4 Dec 2026): new key. Same form retried keeps it.
  useEffect(() => { keyRef.current = newIdempotencyKey() }, [workerId, amount, note])
  const toast = useToast()
  const value = parseMoney(amount)
  const valid = workerId !== '' && amount.trim() !== '' && Number.isFinite(value) && value > 0

  const load = useCallback(async () => {
    try { const [w, e] = await Promise.all([listWorkers(token), listMyWorkerWithdrawals(token)]); setWorkers(w); setEntries(e) }
    catch (err) { setError(err instanceof Error ? err.message : 'تعذر التحميل.'); setErrorDetails(rawErrorDetails(err)); setWorkers((w) => w ?? []) }
  }, [token])
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t) }, [load])

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (busy || !valid) return
    if (!shiftId) { setError('افتح شيفتك أولًا: السحب يخرج من درج الشيفت المفتوح.'); return }
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      const r = await recordWorkerWithdrawal(token, { workerId, amount: value, ...(note.trim() ? { note: note.trim() } : {}), idempotencyKey: keyRef.current })
      toast.success(`تم تسجيل سحب ${money(value)} باسم ${r.workerName}`)
      setAmount(''); setNote(''); keyRef.current = newIdempotencyKey(); await load()
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر تسجيل السحب.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  return (
    <section className="panel" aria-label="مسحوبات العاملين" data-testid="withdrawals-section">
      <div className="panel-heading"><div><h2>مسحوبات العاملين</h2><p>أي مبلغ يأخذه شخص من الدرج (موظف أو عامل) يُسجَّل باسمه ويُخصم من كاش الشيفت. الأسماء يضيفها الأدمن فقط.</p></div></div>
      {!shiftId && <p className="modal-note" data-testid="withdrawals-no-shift">لا يوجد شيفت مفتوح. <button type="button" className="link-button" onClick={onOpenShift}>افتح شيفتك أولًا ←</button></p>}
      <form onSubmit={(e) => void submit(e)} className="calm-device-fields" aria-label="تسجيل سحب" data-testid="withdrawals-form">
        {error && <p role="alert" className="admin-login-error" data-testid="withdrawals-error">{error}<ErrorDetails text={errorDetails} /></p>}
        <label>الشخص<select value={workerId} onChange={(e) => setWorkerId(e.target.value)} aria-label="الشخص" data-testid="withdrawals-person"><option value="">اختر الاسم</option>{(workers ?? []).map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
        {workers !== null && workers.length === 0 && <p className="modal-note">لا توجد أسماء في القائمة. يضيف الأدمن الأشخاص من صفحة «العاملون».</p>}
        <label>المبلغ (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ السحب" data-testid="withdrawals-amount" /></label>
        <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" maxLength={300} aria-label="ملاحظة السحب" data-testid="withdrawals-note" /></label>
        <Button type="submit" data-testid="withdrawals-submit" disabled={busy || !valid || !shiftId}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السحب'}</Button>
      </form>
      <h3>سحوباتك في هذا الشيفت</h3>
      {entries.length === 0 ? <p className="subheading" data-testid="withdrawals-empty">لا توجد سحوبات مسجلة بعد.</p> : (
        <div className="record-table-wrap">
          <table className="record-table" aria-label="سحوباتك في هذا الشيفت" data-testid="withdrawals-table">
            <thead><tr><th scope="col">الشخص</th><th scope="col">المبلغ</th><th scope="col">الوقت</th><th scope="col">ملاحظة</th></tr></thead>
            <tbody>{entries.map((x) => <tr key={x.id} data-testid="withdrawals-row">
              <td data-testid="withdrawals-row-person">{x.workerName}</td>
              <td className="num" data-testid="withdrawals-row-amount">{money(x.amount)}</td>
              <td className="num">{time(x.createdAt)}</td>
              <td className="rec-note">{x.note || '—'}</td>
            </tr>)}</tbody>
          </table>
        </div>
      )}
    </section>
  )
}
