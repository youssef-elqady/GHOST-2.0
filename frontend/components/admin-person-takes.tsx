'use client'

import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import { Status, useLoad } from '@/components/admin-common'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { formatDayTime } from '@/lib/dates'
import { parseMoney } from '@/lib/money'
import { newIdempotencyKey, listAllProducts, getTreasuryPool, type ApiProduct } from '@/lib/ghost-api'
import { listCustomers, type Customer } from '@/lib/api-v2'
import { getPersonTakes, recordCashTake, recordGoodsTake, settleManualDebt, type PersonTakesDetail } from '@/lib/api-manual-debts'
import { chargeableProducts, nextLineToSettle, personMatches, settleAmountFor, settleSpillsOver, takeAmountValid, takeItemLine } from '@/lib/person-takes'

const statusLabel: Record<string, string> = { Open: 'عليه', Settled: 'اتسدد', Reversed: 'ملغي', Hidden: 'مخفي' }

/**
 * What the owner's children took, on their own name (owner, 11 Dec 2026). They are not staff and have no salary: cash
 * leaves the open drawer and goods leave the shelf, both recorded as a debt on the name, and the father settles it.
 * One screen per name: every line, the total, and what was paid.
 */
export function AdminPersonTakes({ token, digits, timezone }: { token: string; digits: DigitMode; timezone: string }) {
  const m = (v: number) => formatCurrency(v, digits)
  const toast = useToast()
  const [query, setQuery] = useState('')
  const [person, setPerson] = useState<Customer | null>(null)
  const [tick, setTick] = useState(0)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [busy, setBusy] = useState(false)
  const [shiftOpen, setShiftOpen] = useState<boolean | null>(null)

  const people = useLoad(() => listCustomers(token), [token])
  // Where the settled money lands is the server's call: the open drawer when a shift is open, the treasury when not.
  // The screen reads that once so the line it shows is the truth, not a guess (ManualDebtsHandler.SettleAsync).
  useEffect(() => {
    let live = true
    getTreasuryPool(token).then((p) => { if (live) setShiftOpen(!!p.openShiftId) }, () => { if (live) setShiftOpen(null) })
    return () => { live = false }
  }, [token])
  const products = useLoad(() => listAllProducts(token), [token])
  const detail = useLoad(
    () => (person ? getPersonTakes(token, person.id) : Promise.resolve(null)),
    [token, person?.id, tick])

  const [cashAmount, setCashAmount] = useState('')
  const [cashNote, setCashNote] = useState('')
  const cashKey = useRef(newIdempotencyKey())

  const [productId, setProductId] = useState('')
  const [quantity, setQuantity] = useState('1')
  const [goodsNote, setGoodsNote] = useState('')
  const goodsKey = useRef(newIdempotencyKey())

  const [settleAmount, setSettleAmount] = useState('')
  const [settleNote, setSettleNote] = useState('')
  const settleKey = useRef(newIdempotencyKey())

  const fail = (err: unknown, fallback: string) => {
    setError(err instanceof Error ? err.message : fallback)
    setErrorDetails(rawErrorDetails(err))
  }

  const matches = useMemo(() => personMatches(people.data ?? [], query, person), [query, people.data, person])
  const shelf = useMemo(() => chargeableProducts(products.data ?? []), [products.data])

  const cashValue = parseMoney(cashAmount)
  const cashValid = takeAmountValid(cashValue)
  const chosen: ApiProduct | undefined = shelf.find((p) => p.id === productId)
  const quantityValue = Number(quantity.replace(',', '.'))
  const goodsValid = !!chosen && Number.isFinite(quantityValue) && quantityValue > 0
  const settleValue = parseMoney(settleAmount)
  const remaining = detail.data?.remaining ?? 0
  const settleValid = Number.isFinite(settleValue) && settleValue > 0 && settleValue <= remaining

  async function takeCash(e: FormEvent) {
    e.preventDefault()
    if (!person || !cashValid || busy) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await recordCashTake(token, { customerId: person.id, amount: cashValue, note: cashNote.trim() || undefined, idempotencyKey: cashKey.current })
      cashKey.current = newIdempotencyKey()
      toast.success(`اتسجل ${m(cashValue)} على ${person.name}. الفلوس خرجت من الدرج.`)
      setCashAmount(''); setCashNote(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر تسجيل السحب.') }
    finally { setBusy(false) }
  }

  async function takeGoods(e: FormEvent) {
    e.preventDefault()
    if (!person || !chosen || !goodsValid || busy) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      await recordGoodsTake(token, { customerId: person.id, productId: chosen.id, quantity: quantityValue, note: goodsNote.trim() || undefined, idempotencyKey: goodsKey.current })
      goodsKey.current = newIdempotencyKey()
      toast.success(`اتسجل ${chosen.name} × ${quantityValue} على ${person.name}. نزل من المخزون.`)
      setProductId(''); setQuantity('1'); setGoodsNote(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر تسجيل الصنف.') }
    finally { setBusy(false) }
  }

  async function settle(e: FormEvent) {
    e.preventDefault()
    if (!person || !detail.data || !settleValid || busy) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      const line = nextLineToSettle(detail.data.lines)
      if (!line) throw new Error('مفيش مبلغ متبقي على الاسم ده.')
      const amount = settleAmountFor(line, settleValue)
      await settleManualDebt(token, line.debtId, { amount, note: settleNote.trim() || undefined, idempotencyKey: settleKey.current })
      settleKey.current = newIdempotencyKey()
      toast.success(`اتحصل ${m(amount)} من ${person.name}. ${shiftOpen === false ? 'دخل الخزنة.' : 'دخل درج الشيفت.'}${settleSpillsOver(line, settleValue) ? ' الباقي فضل على الاسم.' : ''}`)
      setSettleAmount(''); setSettleNote(''); setTick((t) => t + 1)
    } catch (err) { fail(err, 'تعذر التحصيل.') }
    finally { setBusy(false) }
  }

  return <section className="ui-card ui-card--padded" data-testid="person-takes">
    <h2>سحوبات على الاسم</h2>
    <p className="subheading">كل سحب كاش أو صنف بيتسجل على الاسم، والمجموع بيتحصل من هنا.</p>

    <div className="admin-table-tools no-print">
      <label>الاسم
        <input value={person ? person.name : query} onChange={(e) => { setPerson(null); setQuery(e.target.value) }} placeholder="اكتب الاسم" data-testid="person-takes-name" />
      </label>
      {person && <button type="button" className="admin-secondary-button" onClick={() => { setPerson(null); setQuery('') }}>تغيير</button>}
      {!person && matches.map((c) => <button key={c.id} type="button" className="admin-secondary-button" onClick={() => { setPerson(c); setQuery('') }} data-testid="person-takes-pick">{c.name}</button>)}
      {!person && query.trim().length > 0 && matches.length === 0 && <span className="subheading">الاسم مش موجود. اكتبه في خانة الاسم في قسم الديون اليدوية الأول عشان يتسجل.</span>}
    </div>

    {error && <p role="alert" className="admin-login-error">{error}</p>}
    {error && <ErrorDetails text={errorDetails} />}

    {!person ? null : <>
      <Status loading={detail.loading} error={detail.error} errorDetails={detail.errorDetails} />
      {detail.data && <>
        <div className="admin-figure">
          <div className="admin-figure__main" data-testid="person-takes-remaining"><p>المتبقي على {detail.data.name}</p><strong>{m(detail.data.remaining)}</strong></div>
          <div className="admin-figure__aside">
            <div><span>إجمالي اللي اتاخد</span><strong>{m(detail.data.total)}</strong></div>
            <div><span>اللي اتحصل</span><strong>{m(detail.data.paid)}</strong></div>
          </div>
        </div>

        <form className="admin-table-tools no-print" onSubmit={takeCash} aria-label="تسجيل كاش">
          <label>كاش<input inputMode="decimal" value={cashAmount} onChange={(e) => setCashAmount(e.target.value)} data-testid="person-takes-cash-amount" /></label>
          <label>ملاحظة<input value={cashNote} onChange={(e) => setCashNote(e.target.value)} data-testid="person-takes-cash-note" /></label>
          <button type="submit" className="admin-primary-button" disabled={!cashValid || busy} data-testid="person-takes-cash-submit">سجّل كاش</button>
        </form>

        <form className="admin-table-tools no-print" onSubmit={takeGoods} aria-label="تسجيل صنف">
          <label>الصنف
            <select value={productId} onChange={(e) => setProductId(e.target.value)} data-testid="person-takes-product">
              <option value="">اختر صنف</option>
              {shelf.map((p) => <option key={p.id} value={p.id}>{p.name} — {m(p.salePrice)}</option>)}
            </select>
          </label>
          <label>الكمية<input inputMode="decimal" value={quantity} onChange={(e) => setQuantity(e.target.value)} data-testid="person-takes-quantity" /></label>
          <label>ملاحظة<input value={goodsNote} onChange={(e) => setGoodsNote(e.target.value)} /></label>
          <button type="submit" className="admin-primary-button" disabled={!goodsValid || busy} data-testid="person-takes-goods-submit">سجّل صنف</button>
        </form>

        <form className="admin-table-tools no-print" onSubmit={settle} aria-label="تحصيل">
          <label>تحصيل مبلغ<input inputMode="decimal" value={settleAmount} onChange={(e) => setSettleAmount(e.target.value)} data-testid="person-takes-settle-amount" /></label>
          <button type="button" className="admin-secondary-button" onClick={() => setSettleAmount(String(remaining))}>كل المتبقي ({m(remaining)})</button>
          <label>ملاحظة<input value={settleNote} onChange={(e) => setSettleNote(e.target.value)} /></label>
          <button type="submit" className="admin-primary-button" disabled={!settleValid || busy} data-testid="person-takes-settle-submit">تحصيل</button>
          <span className="subheading">{shiftOpen === false ? 'مفيش شيفت مفتوح، فالمبلغ هيدخل الخزنة.' : 'المبلغ هيدخل درج الشيفت المفتوح.'}</span>
        </form>

        {detail.data.lines.length === 0
          ? <p className="subheading">مفيش حاجة مسجلة على الاسم ده.</p>
          : <div className="record-table-wrap"><table className="record-table" data-testid="person-takes-lines" aria-label="سحوبات الاسم">
            <thead><tr><th scope="col">اليوم</th><th scope="col">اللي اتاخد</th><th scope="col">المبلغ</th><th scope="col">اتحصل</th><th scope="col">الباقي</th><th scope="col">الحالة</th></tr></thead>
            <tbody>{detail.data.lines.map((line) => <tr key={line.debtId}>
              <td><bdi>{formatDayTime(line.takenAt, timezone, digits)}</bdi></td>
              <td>{line.reason}{line.items.map((raw, i) => {
                const it = takeItemLine(raw)
                return <span key={`${raw}-${i}`} className="subheading" data-testid="person-takes-item">
                  {' · '}{it.name}
                  {it.quantity ? <>{' · الكمية '}<span className="num-ltr">{it.quantity}</span></> : null}
                  {it.amount !== null ? <>{' · '}<span className="num-ltr">{m(it.amount)}</span></> : null}
                </span>
              })}</td>
              <td className="admin-mono num">{m(line.amount)}</td>
              <td className="admin-mono num">{m(line.paid)}</td>
              <td className="admin-mono num">{m(line.remaining)}</td>
              <td>{statusLabel[line.status] ?? line.status}</td>
            </tr>)}</tbody>
          </table></div>}
      </>}
    </>}
  </section>
}
