'use client'

import Link from 'next/link'
import { useRef, useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Drawer } from '@/components/drawer'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { getDebt, getDebts, recordDebtPayment, type DebtRow } from '@/lib/api-debts'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { AdminManualDebts } from '@/components/admin-manual-debts'
import { AdminCustomers } from '@/components/admin-customers'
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
      {data.items.length === 0 ? <Empty title="لا توجد ديون مسجلة" description="تظهر هنا الفواتير التي دُفع جزء منها فقط." /> : data.items.map((x) => <div key={x.saleId} className="calm-device-row" data-testid="debt-row">
        <strong>{x.customerName} <span className="calm-device-rate">· <bdi>{x.invoiceNumber}</bdi></span></strong>
        <span className="admin-mono"><strong>{m(x.remaining)}</strong></span>
        <Badge tone={x.status === 'Settled' ? 'success' : 'warning'}>{statusLabel[x.status] ?? x.status}</Badge>
        <Button variant="secondary" size="sm" onClick={() => { setOpenId(x.saleId); setError(''); setErrorDetails(undefined) }}>تفاصيل وسداد</Button>
      </div>)}
    </>}
    {openId && detail.data && <Drawer title={`دين ${detail.data.debt.customerName}`} onClose={() => { setOpenId(''); setError(''); setErrorDetails(undefined) }}>
      <div data-testid="debt-detail" className="calm-device-fields">
        {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
        <dl className="calm-detail-list">
          <div><dt>الفاتورة</dt><dd><Link href={`/admin/sales/${detail.data.debt.saleId}`}><bdi>{detail.data.debt.invoiceNumber}</bdi></Link></dd></div>
          <div><dt>الكاشير</dt><dd>{detail.data.debt.cashierName ?? '—'}</dd></div>
          <div><dt>التاريخ</dt><dd>{when(detail.data.debt.createdAt, timezone)}</dd></div>
          <div><dt>الدين</dt><dd className="admin-mono">{m(detail.data.debt.amount)}</dd></div>
          <div><dt>المسدد</dt><dd className="admin-mono">{m(detail.data.debt.paid)}</dd></div>
          <div><dt>المتبقي</dt><dd className="admin-mono"><strong>{m(detail.data.debt.remaining)}</strong></dd></div>
        </dl>
        {detail.data.debt.remaining > 0 && <form onSubmit={(e) => void pay(detail.data!.debt, e)} aria-label="تسجيل سداد دين" className="calm-device-fields">
          <label>المبلغ المستلم (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ سداد الدين" /></label>
          <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" aria-label="ملاحظة السداد" /></label>
          <Button type="submit" disabled={busy}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السداد'}</Button>
        </form>}
        <h3>سدادات هذا الدين</h3>
        {detail.data.payments.length === 0 ? <p>لا توجد سدادات بعد.</p> : <ul className="calm-invoice-lines">{detail.data.payments.map((p) => <li key={p.id}><strong className="admin-mono">{m(p.amount)}</strong><p>{when(p.createdAt, timezone)}{p.note ? ` · ${p.note}` : ''}</p></li>)}</ul>}
      </div>
    </Drawer>}
      <AdminCustomers token={token} />
    <AdminManualDebts token={token} digits={digits} />
  </div>
}
