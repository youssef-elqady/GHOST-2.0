'use client'

import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { createWorker, listMyWorkerWithdrawals, listWorkers, recordWorkerWithdrawal, type MyWorkerWithdrawal, type Worker } from '@/lib/api-v2'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { rawErrorDetails } from '@/lib/error-details'
import { formatMoney as money, parseMoney } from '@/lib/money'
import { foldName } from '@/lib/customer-search'

const time = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short' })

/**
 * Cash a worker takes from the drawer. Each entry is recorded under the person's name and lowers the cash the shift is expected
 * to hold. Staff see only the entries of this shift: no wage, no balance, no totals per person, no drawer figures.
 */
export function StaffWorkerWithdrawals({ token, shiftId, onOpenShift }: { token: string; shiftId: string | null; onOpenShift: () => void }) {
  const [workers, setWorkers] = useState<Worker[] | null>(null)
  const [entries, setEntries] = useState<MyWorkerWithdrawal[]>([])
  const [workerId, setWorkerId] = useState('')
  const [newName, setNewName] = useState('')
  const [adding, setAdding] = useState(false)
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const keyRef = useRef(newIdempotencyKey())
  const toast = useToast()
  const value = parseMoney(amount)
  const valid = workerId !== '' && amount.trim() !== '' && Number.isFinite(value) && value > 0

  const load = useCallback(async () => {
    try { const [w, e] = await Promise.all([listWorkers(token), listMyWorkerWithdrawals(token)]); setWorkers(w); setEntries(e) }
    catch (err) { setError(err instanceof Error ? err.message : 'تعذر التحميل.'); setErrorDetails(rawErrorDetails(err)); setWorkers((w) => w ?? []) }
  }, [token])
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t) }, [load])

  async function addWorker() {
    const name = newName.trim()
    if (!name || adding) return
    setAdding(true); setError(''); setErrorDetails(undefined)
    try { const w = await createWorker(token, name); setWorkers((l) => (l && l.some((x) => x.id === w.id) ? l : [...(l ?? []), w])); setWorkerId(w.id); setNewName(''); toast.success(`تمت إضافة ${w.name} إلى القائمة`) }
    catch (err) { setError(err instanceof Error ? err.message : 'تعذرت الإضافة.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setAdding(false) }
  }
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
  const nameTaken = workers?.some((w) => foldName(w.name) === foldName(newName)) ?? false

  return (
    <section className="panel" aria-label="مسحوبات العاملين">
      <div className="panel-heading"><div><h2>مسحوبات العاملين</h2><p>أي مبلغ يأخذه عامل من الدرج يُسجَّل باسمه ويُخصم من كاش الشيفت.</p></div></div>
      {!shiftId && <p className="modal-note">لا يوجد شيفت مفتوح. <button type="button" className="link-button" onClick={onOpenShift}>افتح شيفتك أولًا ←</button></p>}
      <form onSubmit={(e) => void submit(e)} className="calm-device-fields" aria-label="تسجيل سحب">
        {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
        <label>العامل<select value={workerId} onChange={(e) => setWorkerId(e.target.value)} aria-label="العامل"><option value="">اختر الاسم</option>{(workers ?? []).map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
        <div className="withdraw-add"><input value={newName} onChange={(e) => setNewName(e.target.value)} placeholder="اسم عامل جديد (يُضاف مرة واحدة)" maxLength={100} aria-label="اسم عامل جديد" /><Button type="button" variant="secondary" size="sm" disabled={adding || !newName.trim() || nameTaken} onClick={() => void addWorker()}>إضافة للقائمة</Button></div>
        {nameTaken && newName.trim() !== '' && <p className="modal-note">هذا الاسم موجود في القائمة بالفعل.</p>}
        <label>المبلغ (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ السحب" /></label>
        <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" maxLength={300} aria-label="ملاحظة السحب" /></label>
        <Button type="submit" disabled={busy || !valid || !shiftId}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السحب'}</Button>
      </form>
      <h3>سحوباتك في هذا الشيفت</h3>
      {entries.length === 0 ? <p className="subheading">لا توجد سحوبات مسجلة بعد.</p> : <ul className="calm-invoice-lines">{entries.map((x) => <li key={x.id}><strong>{x.workerName} · {money(x.amount)}</strong><p>{time(x.createdAt)}{x.note ? ` · ${x.note}` : ''}</p></li>)}</ul>}
    </section>
  )
}
