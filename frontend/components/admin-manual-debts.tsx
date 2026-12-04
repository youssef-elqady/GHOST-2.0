'use client'

import { useRef, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { Status, useLoad } from '@/components/admin-common'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { parseMoney } from '@/lib/money'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { listCustomers, listWorkers, type Customer, type Worker } from '@/lib/api-v2'
import { hideManualDebt, listManualDebts, recordManualDebt, reverseManualDebt, settleManualDebt, type ManualDebtRow } from '@/lib/api-manual-debts'

const statusLabel: Record<string, string> = { Open: 'غير مسدد', Settled: 'مسدد بالكامل', Reversed: 'ملغي', Hidden: 'مخفي' }

/** Debts the Admin writes on any person by name. Recording moves no cash; settlement brings money into the open drawer. No edit, no delete: reverse (before any money) or hide. */
export function AdminManualDebts({ token, digits }: { token: string; digits: DigitMode }) {
  const m = (v: number) => formatCurrency(v, digits)
  const toast = useToast()
  const [tick, setTick] = useState(0)
  const [showHidden, setShowHidden] = useState(false)
  const list = useLoad(() => listManualDebts(token, showHidden), [token, showHidden, tick])
  const people = useLoad(async () => ({ customers: await listCustomers(token), workers: await listWorkers(token) }), [token])

  const [name, setName] = useState('')
  const [amount, setAmount] = useState('')
  const [reason, setReason] = useState('')
  const [customerId, setCustomerId] = useState('')
  const [workerId, setWorkerId] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const keyRef = useRef(newIdempotencyKey())

  const [settleId, setSettleId] = useState('')
  const [settleAmount, setSettleAmount] = useState('')
  const [settleNote, setSettleNote] = useState('')
  const settleKey = useRef(newIdempotencyKey())
  const [reverseId, setReverseId] = useState('')
  const [reverseReason, setReverseReason] = useState('')

  const fail = (err: unknown, fallback: string) => { setError(err instanceof Error ? err.message : fallback); setErrorDetails(rawErrorDetails(err)) }
  const value = parseMoney(amount)
  const valid = name.trim().length > 0 && Number.isFinite(value) && value > 0 && reason.trim().length > 0

  async function record(e: FormEvent) {
    e.preventDefault()
    if (busy || !valid) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await recordManualDebt(token, { debtorName: name.trim(), amount: value, reason: reason.trim(), customerId: customerId || null, workerId: workerId || null, idempotencyKey: keyRef.current })
      keyRef.current = newIdempotencyKey()
      toast.success(`تم تسجيل دين ${m(value)} على ${name.trim()}. لم يتحرك أي نقد.`)
      setName(''); setAmount(''); setReason(''); setCustomerId(''); setWorkerId(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر تسجيل الدين.') }
    finally { setBusy(false) }
  }

  async function settle(row: ManualDebtRow, e: FormEvent) {
    e.preventDefault()
    const v = parseMoney(settleAmount)
    if (!Number.isFinite(v) || v <= 0) { fail(new Error('اكتب المبلغ بالأرقام، وبقيمة أكبر من صفر.'), ''); return }
    if (v > row.remaining) { fail(new Error(`المبلغ أكبر من المتبقي (${m(row.remaining)}).`), ''); return }
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await settleManualDebt(token, row.id, { amount: v, note: settleNote.trim() || undefined, idempotencyKey: settleKey.current })
      settleKey.current = newIdempotencyKey()
      toast.success(`تم تحصيل ${m(v)} من ${row.debtorName}. دخل المبلغ في الخزنة.`)
      setSettleId(''); setSettleAmount(''); setSettleNote(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر التحصيل. يمكنك المحاولة مرة أخرى دون خطر التكرار.') }
    finally { setBusy(false) }
  }

  async function reverse(row: ManualDebtRow, e: FormEvent) {
    e.preventDefault()
    if (!reverseReason.trim()) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await reverseManualDebt(token, row.id, reverseReason.trim())
      toast.success(`تم إلغاء دين ${row.debtorName}.`)
      setReverseId(''); setReverseReason(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر الإلغاء.') }
    finally { setBusy(false) }
  }

  async function hide(row: ManualDebtRow) {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await hideManualDebt(token, row.id); toast.success(`تم إخفاء دين ${row.debtorName}. السجل محفوظ.`); setTick((t) => t + 1) }
    catch (err) { fail(err, 'تعذر الإخفاء.') }
    finally { setBusy(false) }
  }

  const rows = list.data ?? []
  return <details className="ui-card ui-card--padded ov-more" data-testid="manual-debts">
    <summary>ديون مسجلة يدويًا (أي شخص)</summary>
    <div style={{ display: 'grid', gap: 12, marginTop: 10 }}>
      <p className="modal-note">تسجيل الدين لا يحرك أي نقد. التحصيل هو اللي بيدخل الفلوس في الخزنة، وميزيدش عن المتبقي. مفيش تعديل أو حذف: الغلط يتلغي بسبب، أو يتخفى.</p>
      {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
      <form onSubmit={(e) => void record(e)} className="calm-device-fields" aria-label="تسجيل دين">
        <label>اسم الشخص<input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} data-testid="md-name" /></label>
        <label>المبلغ (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} data-testid="md-amount" /></label>
        <label>السبب<input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} data-testid="md-reason" /></label>
        <label>عميل مسجل (اختياري)<select value={customerId} onChange={(e) => setCustomerId(e.target.value)}><option value="">بدون</option>{(people.data?.customers ?? []).map((c: Customer) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        <label>عامل مسجل (اختياري)<select value={workerId} onChange={(e) => setWorkerId(e.target.value)}><option value="">بدون</option>{(people.data?.workers ?? []).map((w: Worker) => <option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
        <Button type="submit" disabled={busy || !valid} data-testid="md-record">{busy ? 'جارٍ الحفظ…' : 'تسجيل الدين'}</Button>
      </form>
      <label className="admin-check"><input type="checkbox" checked={showHidden} onChange={(e) => setShowHidden(e.target.checked)} /> عرض المخفي أيضًا</label>
      <Status loading={list.loading} error={list.error} />
      {rows.length === 0 && !list.loading ? <p className="subheading">لا توجد ديون مسجلة.</p> : (
        <div className="record-table-wrap"><table className="record-table" aria-label="الديون المسجلة">
          <thead><tr><th scope="col">الاسم</th><th scope="col">المتبقي</th><th scope="col">الإجمالي</th><th scope="col">الحالة</th><th scope="col">إجراءات</th></tr></thead>
          <tbody>
          {rows.map((row) => <tr key={row.id} data-testid={`md-row-${row.id}`}>
            <td><strong>{row.debtorName}</strong></td>
            <td className="num">{m(row.remaining)}</td>
            <td className="num">{m(row.amount)}</td>
            <td>{statusLabel[row.status] ?? row.status}</td>
            <td className="rec-actions">
            {row.status === 'Open' && <>
              {settleId === row.id ? (
                <form onSubmit={(e) => void settle(row, e)}>
                  <input inputMode="decimal" dir="ltr" placeholder="المبلغ" value={settleAmount} onChange={(e) => { setSettleAmount(e.target.value); settleKey.current = newIdempotencyKey() }} aria-label="مبلغ التحصيل" />
                  <input placeholder="ملاحظة (اختياري)" value={settleNote} onChange={(e) => setSettleNote(e.target.value)} maxLength={300} aria-label="ملاحظة التحصيل" />
                  <Button type="submit" disabled={busy}>تحصيل</Button>
                  <Button type="button" variant="secondary" onClick={() => setSettleId('')}>إلغاء</Button>
                </form>
              ) : reverseId === row.id ? (
                <form onSubmit={(e) => void reverse(row, e)}>
                  <input placeholder="سبب الإلغاء" value={reverseReason} onChange={(e) => setReverseReason(e.target.value)} maxLength={500} aria-label="سبب الإلغاء" />
                  <Button type="submit" disabled={busy || !reverseReason.trim()}>تأكيد الإلغاء</Button>
                  <Button type="button" variant="secondary" onClick={() => setReverseId('')}>رجوع</Button>
                </form>
              ) : <>
                <Button type="button" variant="secondary" size="sm" onClick={() => { setSettleId(row.id); setReverseId('') }}>تحصيل</Button>
                <Button type="button" variant="secondary" size="sm" onClick={() => { setReverseId(row.id); setSettleId('') }}>إلغاء الدين</Button>
                <Button type="button" variant="secondary" size="sm" onClick={() => void hide(row)}>إخفاء</Button>
              </>}
            </>}
            </td>
          </tr>)}
          </tbody>
        </table></div>
      )}
    </div>
  </details>
}
