'use client'

import Link from 'next/link'
import { useRef, useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { getDebt, getDebts, recordDebtPayment, type DebtRow } from '@/lib/api-debts'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { parseMoney } from '@/lib/money'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string }

const statusLabel: Record<string, string> = { Open: 'غير مسدد', Partial: 'مسدد جزئيًا', Settled: 'مسدد بالكامل' }

/** Who owes the venue, for which invoice, and what has been paid since. Payments go into the open drawer. */
export function AdminDebts({ token, digits, timezone }: Props) {
  const [status, setStatus] = useState('')
  const [search, setSearch] = useState('')
  const [tick, setTick] = useState(0)
  const [openId, setOpenId] = useState('')
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const keyRef = useRef(newIdempotencyKey())
  const m = (v: number) => formatCurrency(v, digits)

  const list = useLoad(() => getDebts(token, { status: status || undefined, search: search.trim() || undefined }), [token, status, search, tick])
  const detail = useLoad(() => (openId ? getDebt(token, openId) : Promise.resolve(null)), [token, openId, tick])

  async function pay(row: DebtRow, e: React.FormEvent) {
    e.preventDefault()
    setError(''); setErrorDetails(undefined)
    const value = parseMoney(amount)
    if (!Number.isFinite(value) || value <= 0) { setError('اكتب المبلغ بالأرقام، وبقيمة أكبر من صفر.'); return }
    if (value > row.remaining) { setError(`المبلغ أكبر من المتبقي (${m(row.remaining)}).`); return }
    setBusy(true)
    try {
      await recordDebtPayment(token, row.saleId, { amount: value, note: note.trim() || undefined, idempotencyKey: keyRef.current })
      keyRef.current = newIdempotencyKey()
      toast.success(`تم تسجيل ${m(value)} من ${row.customerName}. دخل المبلغ في درج الشيفت المفتوح.`)
      setAmount(''); setNote('')
      setTick((t) => t + 1)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر تسجيل السداد. يمكنك المحاولة مرة أخرى دون خطر التكرار.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  const data = list.data
  return <div className="admin-page-content">
    <PageHeader title="الديون" description="العملاء الذين استلموا طلبهم ودفعوا جزءًا من الفاتورة. هنا تسجّل ما يسددونه لاحقًا، ويدخل في درج الشيفت المفتوح." />
    <div className="admin-table-tools no-print">
      <input value={search} onChange={(e) => setSearch(e.target.value)} placeholder="ابحث باسم العميل أو رقم الفاتورة" aria-label="بحث في الديون" />
      <select value={status} onChange={(e) => setStatus(e.target.value)} aria-label="حالة الدين">
        <option value="">كل الحالات</option><option value="Open">غير مسدد</option><option value="Partial">مسدد جزئيًا</option><option value="Settled">مسدد بالكامل</option>
      </select>
    </div>
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {data && <>
      <div className="admin-stat-grid admin-stat-grid--three">
        <div className="admin-stat-card ui-card"><p>إجمالي المستحق على العملاء</p><strong className="admin-mono" data-testid="debt-total">{m(data.totalOutstanding)}</strong></div>
        <div className="admin-stat-card ui-card"><p>عدد الديون المفتوحة</p><strong className="admin-mono">{data.openCount}</strong></div>
      </div>
      {data.items.length === 0 ? <p>لا توجد ديون مسجلة.</p> : <div className="admin-table-scroll"><table className="admin-data-table">
        <thead><tr><th scope="col">العميل</th><th scope="col">الفاتورة</th><th scope="col">الكاشير</th><th scope="col">التاريخ</th><th scope="col">الدين</th><th scope="col">المسدد</th><th scope="col">المتبقي</th><th scope="col">الحالة</th><th scope="col"><span className="sr-only">إجراء</span></th></tr></thead>
        <tbody>{data.items.map((x) => <tr key={x.saleId} data-testid="debt-row">
          <td><strong>{x.customerName}</strong></td><td className="admin-mono"><Link href={`/admin/sales/${x.saleId}`}>{x.invoiceNumber}</Link></td><td>{x.cashierName ?? '—'}</td><td>{when(x.createdAt, timezone)}</td>
          <td className="admin-mono">{m(x.amount)}</td><td className="admin-mono">{m(x.paid)}</td><td className="admin-mono"><strong>{m(x.remaining)}</strong></td>
          <td>{statusLabel[x.status] ?? x.status}</td>
          <td><button type="button" className="admin-secondary-button" onClick={() => { setOpenId(openId === x.saleId ? '' : x.saleId); setError(''); setErrorDetails(undefined) }}>{openId === x.saleId ? 'إخفاء' : 'تفاصيل وسداد'}</button></td>
        </tr>)}</tbody></table></div>}
    </>}
    {openId && detail.data && <div className="panel" data-testid="debt-detail" style={{ marginTop: 16 }}>
      <div className="panel-heading"><div><h2>{detail.data.debt.customerName}</h2><p>فاتورة {detail.data.debt.invoiceNumber} · المتبقي {m(detail.data.debt.remaining)}</p></div></div>
      {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
      {detail.data.debt.remaining > 0 && <form className="admin-table-tools no-print" onSubmit={(e) => void pay(detail.data!.debt, e)} aria-label="تسجيل سداد دين">
        <label className="admin-filter">المبلغ المستلم (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ سداد الدين" /></label>
        <label className="admin-filter">ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" aria-label="ملاحظة السداد" /></label>
        <button type="submit" className="admin-primary-button" disabled={busy}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السداد'}</button>
      </form>}
      <h3>سدادات هذا الدين</h3>
      {detail.data.payments.length === 0 ? <p>لا توجد سدادات بعد.</p> : <div className="admin-table-scroll"><table className="admin-data-table">
        <thead><tr><th scope="col">التاريخ</th><th scope="col">المبلغ</th><th scope="col">ملاحظة</th></tr></thead>
        <tbody>{detail.data.payments.map((p) => <tr key={p.id}><td>{when(p.createdAt, timezone)}</td><td className="admin-mono">{m(p.amount)}</td><td>{p.note ?? '—'}</td></tr>)}</tbody></table></div>}
    </div>}
  </div>
}
