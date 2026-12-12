'use client'

import Link from 'next/link'
import { useRef, useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { Button } from '@/components/ui/button'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { getDebt, getDebtPeople, payPersonDebt, recordDebtPayment, type DebtSourceRow, type PersonDebtRow } from '@/lib/api-debts'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { parseMoney } from '@/lib/money'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { Card } from '@/components/ui/card'
import { Grid } from '@/components/ui/grid'
import styles from '@/components/admin-debt-detail.module.css'

type BaseProps = { token: string; digits: DigitMode; timezone: string }
type Props = BaseProps & { debtId: string }

/**
 * One debt, on its own page: a person's whole balance with the breakdown under it, or a single invoice's debt.
 * No side panel opens sideways any more (owner, 3 Dec 23:46): everything sits on the page, and the page scrolls normally.
 */
export function AdminDebtDetail({ token, digits, timezone, debtId }: Props) {
  const personKey = debtId.startsWith('sale:') ? '' : debtId
  const saleId = debtId.startsWith('sale:') ? debtId.slice('sale:'.length) : ''
  return personKey
    ? <PersonDebtPage token={token} digits={digits} timezone={timezone} personKey={personKey} />
    : <InvoiceDebtPage token={token} digits={digits} timezone={timezone} saleId={saleId} />
}

function PersonDebtPage({ token, digits, timezone, personKey }: BaseProps & { personKey: string }) {
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [applied, setApplied] = useState<{ paid: number; remaining: number; sources: DebtSourceRow[]; replay: boolean } | null>(null)
  const [tick, setTick] = useState(0)
  const toast = useToast()
  const keyRef = useRef(newIdempotencyKey())
  const m = (v: number) => formatCurrency(v, digits)

  const state = useLoad(async () => {
    const people = await getDebtPeople(token)
    return people.find((p) => p.key === personKey) ?? null
  }, [token, personKey, tick])

  const person: PersonDebtRow | null = state.data ?? null

  async function pay(p: PersonDebtRow, e: React.FormEvent) {
    e.preventDefault()
    setError(''); setErrorDetails(undefined)
    const value = parseMoney(amount)
    if (!Number.isFinite(value) || value <= 0) { setError('اكتب المبلغ بالأرقام، وبقيمة أكبر من صفر.'); return }
    if (value > p.remaining) { setError(`المبلغ أكبر من إجمالي المتبقي على ${p.name} (${m(p.remaining)}).`); return }
    setBusy(true)
    try {
      const result = await payPersonDebt(token, { key: p.key, amount: value, note: note.trim() || undefined, idempotencyKey: keyRef.current, expectedRemaining: p.remaining })
      keyRef.current = newIdempotencyKey()
      setApplied(result)
      setAmount(''); setNote('')
      setTick((t) => t + 1)
      toast.success(result.replay
        ? 'هذا السداد مسجل بالفعل. لم يُخصم شيء إضافي.'
        : `تم تسجيل ${m(result.paid)} من ${p.name}. دخل المبلغ في درج الشيفت المفتوح.`)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر تسجيل السداد. يمكنك المحاولة مرة أخرى دون خطر التكرار.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader title={person ? `دين ${person.name}` : 'دين شخص'} description="إجمالي واحد لكل ما على الشخص، وبيان بكل مصدر تحته. السداد يخصم من أقدم مصدر أولًا." />
    <Link href="/admin/debts" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الديون</Link>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !person && <p role="alert">لا يوجد دين مفتوح على هذا الشخص الآن. قد يكون سُدد بالكامل.</p>}
    {person && <>
      <Grid columns={3} gap={3} className={styles.stats}>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`}><p>الإجمالي</p><strong className="admin-mono" data-testid="person-total">{m(person.total)}</strong></Card>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`}><p>المسدد</p><strong className="admin-mono" data-testid="person-paid">{m(person.paid)}</strong></Card>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`}><p>المتبقي</p><strong className="admin-mono" data-testid="person-remaining">{m(person.remaining)}</strong></Card>
      </Grid>

      <h2 className={styles.sectionTitle}>المصادر</h2>
      <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`} data-testid="person-sources">
        <thead><tr><th scope="col">المصدر</th><th scope="col">التاريخ</th><th scope="col">المبلغ</th><th scope="col">المسدد</th><th scope="col">المتبقي</th></tr></thead>
        <tbody>{person.sources.map((s) => <tr key={`${s.kind}-${s.id}`} data-testid="person-source-row">
          <td>{s.kind === 'Invoice'
            ? <Link href={`/admin/sales/${s.id}`}><bdi>{s.label}</bdi></Link>
            : <span>{s.label} <span className="calm-device-rate">· دين يدوي</span></span>}</td>
          <td>{when(s.at, timezone)}</td>
          <td className="admin-mono">{m(s.amount)}</td>
          <td className="admin-mono">{m(s.paid)}</td>
          <td className="admin-mono"><strong>{m(s.remaining)}</strong></td>
        </tr>)}</tbody>
      </table></div>

      {person.remaining > 0 && <form onSubmit={(e) => void pay(person, e)} aria-label="تسجيل سداد على الشخص" className={`calm-device-fields ${styles.form}`}>
        <h2 className={styles.sectionTitle}>سداد</h2>
        {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
        <label>المبلغ المستلم (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ السداد" /></label>
        <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" aria-label="ملاحظة السداد" /></label>
        <div className={styles.formActions}><Button type="submit" disabled={busy}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السداد'}</Button></div>
      </form>}

      {applied && <section data-testid="payment-applied" className={`calm-device-fields ${styles.result}`}>
        <h2 className={styles.sectionTitle}>{applied.replay ? 'هذا السداد مسجل بالفعل' : 'ما تم بعد السداد'}</h2>
        <p>{applied.replay ? 'لم يُخصم مبلغ إضافي. الرصيد كما هو:' : `المتبقي على ${person.name}: ${m(applied.remaining)}`}</p>
        <div className="record-table-wrap"><table className="record-table" aria-label="مصادر الدين بعد السداد">
          <thead><tr><th scope="col">المصدر</th><th scope="col">المدفوع</th><th scope="col">المتبقي</th></tr></thead>
          <tbody>{applied.sources.map((s) => <tr key={`${s.kind}-${s.id}`}>
            <td>{s.label}</td>
            <td className="admin-mono num">{m(s.paid)}</td>
            <td className="admin-mono num">{s.remaining > 0 ? m(s.remaining) : 'سُدد بالكامل'}</td>
          </tr>)}</tbody>
        </table></div>
      </section>}
    </>}
  </div>
}

function InvoiceDebtPage({ token, digits, timezone, saleId }: BaseProps & { saleId: string }) {
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [tick, setTick] = useState(0)
  const toast = useToast()
  const keyRef = useRef(newIdempotencyKey())
  const m = (v: number) => formatCurrency(v, digits)

  const state = useLoad(() => getDebt(token, saleId), [token, saleId, tick])
  const detail = state.data

  async function pay(e: React.FormEvent) {
    e.preventDefault()
    if (!detail) return
    setError(''); setErrorDetails(undefined)
    const value = parseMoney(amount)
    if (!Number.isFinite(value) || value <= 0) { setError('اكتب المبلغ بالأرقام، وبقيمة أكبر من صفر.'); return }
    if (value > detail.debt.remaining) { setError(`المبلغ أكبر من المتبقي (${m(detail.debt.remaining)}).`); return }
    setBusy(true)
    try {
      await recordDebtPayment(token, saleId, { amount: value, note: note.trim() || undefined, idempotencyKey: keyRef.current })
      keyRef.current = newIdempotencyKey()
      toast.success(`تم تسجيل ${m(value)} من ${detail.debt.customerName}. دخل المبلغ في درج الشيفت المفتوح.`)
      setAmount(''); setNote('')
      setTick((t) => t + 1)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر تسجيل السداد. يمكنك المحاولة مرة أخرى دون خطر التكرار.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader title={detail ? `دين ${detail.debt.customerName}` : 'دين فاتورة'} description="الفاتورة، وما سُدد عليها، وتسجيل سداد جديد يدخل درج الشيفت المفتوح." />
    <Link href="/admin/debts" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الديون</Link>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {detail && <div data-testid="debt-detail" className="calm-device-fields">
      {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
      <dl className={`calm-detail-list ${styles.facts}`}>
        <div><dt>الفاتورة</dt><dd><Link href={`/admin/sales/${detail.debt.saleId}`}><bdi>{detail.debt.invoiceNumber}</bdi></Link></dd></div>
        <div><dt>الكاشير</dt><dd>{detail.debt.cashierName ?? '—'}</dd></div>
        <div><dt>التاريخ</dt><dd>{when(detail.debt.createdAt, timezone)}</dd></div>
        <div><dt>الدين</dt><dd className="admin-mono">{m(detail.debt.amount)}</dd></div>
        <div><dt>المسدد</dt><dd className="admin-mono">{m(detail.debt.paid)}</dd></div>
        <div><dt>المتبقي</dt><dd className="admin-mono"><strong>{m(detail.debt.remaining)}</strong></dd></div>
      </dl>
      {detail.debt.remaining > 0 && <form onSubmit={(e) => void pay(e)} aria-label="تسجيل سداد دين" className={`calm-device-fields ${styles.form}`}>
        <label>المبلغ المستلم (ج.م)<input inputMode="decimal" dir="ltr" value={amount} onChange={(e) => { setAmount(e.target.value); keyRef.current = newIdempotencyKey() }} aria-label="مبلغ سداد الدين" /></label>
        <label>ملاحظة<input value={note} onChange={(e) => setNote(e.target.value)} placeholder="اختياري" aria-label="ملاحظة السداد" /></label>
        <div className={styles.formActions}><Button type="submit" disabled={busy}>{busy ? 'جارٍ الحفظ…' : 'تسجيل السداد'}</Button></div>
      </form>}
      <h3 className={styles.sectionTitle}>سدادات هذا الدين</h3>
      {detail.payments.length === 0 ? <p>لا توجد سدادات بعد.</p> : (
        <div className="record-table-wrap"><table className="record-table" aria-label="سدادات هذا الدين">
          <thead><tr><th scope="col">المبلغ</th><th scope="col">الوقت</th><th scope="col">ملاحظة</th></tr></thead>
          <tbody>{detail.payments.map((p) => <tr key={p.id}>
            <td className="admin-mono num">{m(p.amount)}</td>
            <td className="num">{when(p.createdAt, timezone)}</td>
            <td className="rec-note">{p.note || '—'}</td>
          </tr>)}</tbody>
        </table></div>
      )}
    </div>}
  </div>
}
