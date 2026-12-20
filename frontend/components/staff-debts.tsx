'use client'

import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Drawer } from '@/components/drawer'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad } from '@/components/admin-common'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { getStaffDebts, recordStaffDebtPayment, type StaffDebt } from '@/lib/api-v2'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { rawErrorDetails } from '@/lib/error-details'
import { formatMoney as money, parseMoney } from '@/lib/money'

/**
 * Debts as staff see them: the debt of the person whose name is typed, with what is still owed. No payment history, no
 * invoice details, no drawer figures, and no list of everyone who owes (the server answers one name at a time). Customers
 * who paid in full are not returned. A payment goes into this staff member's open shift.
 */
export function StaffDebts({ token, shiftId, onOpenShift }: { token: string; shiftId: string | null; onOpenShift: () => void }) {
  const [tick, setTick] = useState(0)
  const [search, setSearch] = useState('')
  const [openId, setOpenId] = useState('')
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const keyRef = useRef(newIdempotencyKey())
  const toast = useToast()
  // The server answers for the name it is given and never with the register, so nothing is asked until a name is typed,
  // and the typing is debounced so one keystroke is not one request.
  const [asked, setAsked] = useState('')
  useEffect(() => { const timer = setTimeout(() => setAsked(search.trim()), 250); return () => clearTimeout(timer) }, [search])
  const list = useLoad(() => (asked ? getStaffDebts(token, asked) : Promise.resolve({ items: [] as StaffDebt[] })), [tick, token, asked])
  const rows = list.data?.items ?? []
  const selected = list.data?.items.find((d) => d.customerId === openId)
  const value = parseMoney(amount)
  const valid = amount.trim() !== '' && Number.isFinite(value) && value > 0 && selected !== undefined && value <= selected.remaining

  function close() { setOpenId(''); setAmount(''); setNote(''); setError(''); setErrorDetails(undefined); keyRef.current = newIdempotencyKey() }
  async function pay(d: StaffDebt, e: FormEvent) {
    e.preventDefault()
    if (busy || !valid) return
    if (!shiftId) { setError('افتح شيفتك أولًا: السداد يدخل درج الشيفت المفتوح.'); return }
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await recordStaffDebtPayment(token, d.customerId, { amount: value, ...(note.trim() ? { note: note.trim() } : {}), idempotencyKey: keyRef.current })
      toast.success(`تم تسجيل سداد ${money(value)} من ${d.customerName}`)
      close(); setTick((t) => t + 1)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر تسجيل السداد.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  return (
    <section className="panel" aria-label="الديون">
      <div className="panel-heading"><div><h2>الديون</h2><p>ابحث باسم العميل لتعرف المتبقي عليه، ثم «سداد» عند استلام مبلغ منه.</p></div></div>
      {!shiftId && <p className="modal-note">لا يوجد شيفت مفتوح. <button type="button" className="link-button" onClick={onOpenShift}>افتح شيفتك أولًا ←</button></p>}
      <input className="staff-search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="ابحث باسم العميل" aria-label="بحث في الديون" />
      <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
      {list.data && (rows.length === 0 ? <Empty title={asked ? 'لا توجد نتيجة' : 'ابحث باسم العميل'} description={asked ? 'جرّب اسمًا آخر.' : 'اكتب اسم العميل لتعرف المتبقي عليه.'} /> : rows.map((d) => (
        <div key={d.customerId} className="invoice-row debt-row" data-testid="staff-debt-row">
          <strong>{d.customerName}</strong>
          <span className="calm-device-rate"><strong>{money(d.remaining)}</strong></span>
          <Button variant="secondary" size="sm" onClick={() => { setOpenId(d.customerId); keyRef.current = newIdempotencyKey() }}>سداد</Button>
        </div>
      )))}
      {selected && <Drawer title={`سداد ${selected.customerName}`} onClose={close}>
        <form onSubmit={(e) => void pay(selected, e)} className="calm-device-fields" aria-label="تسجيل سداد">
          {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
          <dl className="calm-detail-list"><div><dt>المتبقي على العميل</dt><dd><strong>{money(selected.remaining)}</strong></dd></div></dl>
          <label>المبلغ المستلم (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ السداد" aria-invalid={amount.trim() !== '' && !valid} /></label>
          {amount.trim() !== '' && Number.isFinite(value) && value > selected.remaining && <p className="admin-login-error" role="alert">المبلغ أكبر من المتبقي ({money(selected.remaining)}).</p>}
          <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" maxLength={300} aria-label="ملاحظة السداد" /></label>
          <Button type="submit" disabled={busy || !valid || !shiftId}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السداد'}</Button>
        </form>
      </Drawer>}
    </section>
  )
}
