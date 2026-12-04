'use client'

import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { getCurrentBusinessDay, getProducts, getVenueToday, type ApiProduct } from '@/lib/ghost-api'
import { listDayDate, venueDayRange } from '@/lib/venue-day'
import { getConsumptions, recordConsumption, type ConsumptionRow } from '@/lib/api-expenses'
import { rawErrorDetails } from '@/lib/error-details'
import { formatMoney as money, parseMoney } from '@/lib/money'
import { sumMoney } from '@/lib/money-sum'
import { formatDayTime, VENUE_TZ } from '@/lib/dates'

const time = (iso: string) => formatDayTime(iso, VENUE_TZ)

/** What a staff member takes for themselves (a drink, a snack). It is charged to them at the staff price the Admin set. */
export function StaffDrinks({ token }: { token: string }) {
  const [products, setProducts] = useState<ApiProduct[] | null>(null)
  const [rows, setRows] = useState<ConsumptionRow[]>([])
  const [productId, setProductId] = useState('')
  const [qty, setQty] = useState('1')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const q = parseMoney(qty)
  const valid = productId !== '' && Number.isFinite(q) && q > 0
  const dayTotal = sumMoney(rows.map((x) => x.amount))

  const load = useCallback(async () => {
    try {
      // The day is the open business day when there is one - a drink at 00:30 during a shift that opened at 20:00
      // belongs to that shift's day, the unit collections and reconciliation use - and the venue's calendar date
      // only when no business day is open. Both come from the server on the one Cairo clock, never from this
      // computer's midnight.
      const [p, r] = await Promise.all([
        getProducts(token),
        Promise.all([getCurrentBusinessDay(token), getVenueToday(token)]).then(([day, venue]) => {
          const range = venueDayRange(listDayDate(day?.businessDate, venue.date))
          return getConsumptions(token, range.from, range.to)
        }),
      ])
      setProducts(p.filter((x) => !x.isIngredient)); setRows(r.items)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر التحميل.'); setErrorDetails(rawErrorDetails(err)); setProducts((p) => p ?? []) }
  }, [token])
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t) }, [load])

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (busy || !valid) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      const r = await recordConsumption(token, { productId, quantity: q, note: note.trim() || null })
      toast.success(`تم التسجيل عليك: ${money(r.amount)}`)
      setQty('1'); setNote(''); await load()
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر التسجيل.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  return (
    <section className="panel" aria-label="مشروباتي">
      <div className="panel-heading"><div><h2>مشروباتي</h2><p>أي حاجة تاخدها لنفسك تتسجل عليك بسعر الموظفين.</p></div></div>
      <form onSubmit={(e) => void submit(e)} className="calm-device-fields" aria-label="تسجيل مشروب">
        {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
        <label>الصنف<select value={productId} onChange={(e) => setProductId(e.target.value)} aria-label="الصنف"><option value="">اختر الصنف</option>{(products ?? []).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
        <label>الكمية<input className="field-narrow" inputMode="decimal" dir="ltr" value={qty} onChange={(e) => setQty(e.target.value)} aria-label="الكمية" /></label>
        <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" maxLength={300} aria-label="ملاحظة" /></label>
        <Button type="submit" disabled={busy || !valid}>{busy ? 'جارٍ الحفظ…' : 'سجّل عليّ'}</Button>
      </form>
      <h3>اللي سجلته في يوم العمل</h3>
      {rows.length === 0 ? <p className="subheading">لا يوجد شيء مسجل بعد.</p> : (
        <div className="record-table-wrap">
          <table className="record-table" data-testid="drinks-day-table" aria-label="اللي سجلته في يوم العمل">
            <thead><tr>
              <th scope="col">الصنف</th><th scope="col">الكمية</th><th scope="col">سعر الوحدة</th><th scope="col">الإجمالي</th><th scope="col">الوقت</th>
            </tr></thead>
            <tbody>{rows.map((x) => <tr key={x.id} data-testid="drinks-day-row">
              <td>{x.productName}{x.isReversal ? ' (ملغي)' : ''}</td>
              <td className="num">{x.quantity}</td>
              <td className="num">{money(x.unitPrice)}</td>
              <td className="num">{money(x.amount)}</td>
              <td className="rec-time">{time(x.takenAt)}</td>
            </tr>)}</tbody>
            <tfoot><tr>
              <td colSpan={3}>إجمالي يوم العمل ({rows.length} سجل)</td>
              <td className="num" data-testid="drinks-day-total">{money(dayTotal)}</td>
              <td />
            </tr></tfoot>
          </table>
        </div>
      )}
    </section>
  )
}
