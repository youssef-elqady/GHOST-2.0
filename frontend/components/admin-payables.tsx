'use client'

import { useRef, useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad } from '@/components/admin-common'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { formatDay } from '@/lib/dates'
import { newIdempotencyKey } from '@/lib/ghost-api'
import { getAdminPayables, settleAdminPayable, type AdminPayableRow } from '@/lib/api-payables'
import { canRepay, repayableNow } from '@/lib/payables'
import { useToast } from '@/components/toast'
import { rawErrorDetails } from '@/lib/error-details'
import { ErrorDetails } from '@/components/error-details'
import { Card } from '@/components/ui/card'
import { Grid } from '@/components/ui/grid'
import { Empty } from '@/components/ui/empty'
import styles from '@/components/admin-payables.module.css'

type Props = { token: string; digits: DigitMode; timezone: string }

/**
 * مستحقاتي: the money his own pocket paid for the venue, what came back, and what is still owed.
 *
 * One report, as he asked (11 Dec 2026): paid, repaid, remaining. A repayment comes out of the treasury on the same
 * settlement path every other payment uses, so it is guarded by what the treasury actually holds and can be partial.
 * Reversing an outside expense cancels its payable, and the row says so instead of quietly disappearing.
 */
export function AdminPayables({ token, digits, timezone }: Props) {
  const [reload, setReload] = useState(0)
  const state = useLoad(() => getAdminPayables(token), [token, reload])
  const [open, setOpen] = useState<string | null>(null)
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ tone: 'good' | 'bad'; text: string; details?: string } | null>(null)
  const toast = useToast()
  // One key per payable per attempt: a double tap returns the repayment that already happened instead of paying twice.
  const keys = useRef<Record<string, string>>({})

  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)

  function startRepay(row: AdminPayableRow) {
    setOpen(row.id)
    setMessage(null)
    setNote('')
    setAmount(String(repayableNow(row.remaining, d?.treasuryPool ?? 0)))
  }

  async function submit(row: AdminPayableRow) {
    if (busy) return
    const value = Number(amount)
    if (!canRepay(value, row.remaining, d?.treasuryPool ?? 0)) {
      setMessage({ tone: 'bad', text: 'اكتب مبلغ أكبر من صفر، وفي حدود اللي فاضل لك واللي في الخزنة.' })
      return
    }
    setBusy(true)
    setMessage(null)
    try {
      const key = keys.current[row.id] ?? newIdempotencyKey()
      keys.current[row.id] = key
      const result = await settleAdminPayable(token, row.id, value, note, key)
      delete keys.current[row.id]
      toast.success(`اترد لك ${m(result.amount)} من الخزنة.`)
      setMessage({ tone: 'good', text: `اترد لك ${m(result.amount)}. فاضل لك على المصروف ده ${m(result.remaining)}.` })
      setOpen(null)
      setAmount('')
      setNote('')
      setReload((x) => x + 1)
    } catch (error) {
      setMessage({
        tone: 'bad',
        text: error instanceof Error ? error.message : 'تعذر الردّ.',
        details: rawErrorDetails(error),
      })
    } finally {
      setBusy(false)
    }
  }

  const repayable = d ? repayableNow(d.totalRemaining, d.treasuryPool) : 0

  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader
      title="مستحقاتي"
      description="الفلوس اللي دفعتها من جيبك للمكان: دفعت كام، اترد لك كام، وفاضل لك كام. المصروف نفسه بيتسجل مصروف على المكان زي ما هو، والمستحق سجل جنبه."
    />
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} skeleton="stats" />
    {d && <>
      <Grid columns={4} gap={3} className={styles.stats}>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`} data-testid="payables-paid"><p>دفعت من جيبك</p><strong className="admin-mono">{m(d.totalPaid)}</strong></Card>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`} data-testid="payables-settled"><p>اترد لك</p><strong className="admin-mono">{m(d.totalSettled)}</strong></Card>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`} data-testid="payables-remaining"><p>فاضل لك</p><strong className="admin-mono">{m(d.totalRemaining)}</strong></Card>
        <Card density="compact" className={`admin-stat-card ${styles.stat}`} data-testid="payables-pool"><p>اللي في الخزنة الآن</p><strong className="admin-mono">{m(d.treasuryPool)}</strong></Card>
      </Grid>
      {d.treasuryBlocked && <p className={`subheading ${styles.note}`} role="alert" data-testid="payables-pool-blocked">الخزنة مش ظاهرة دلوقتي: {d.treasuryBlocked}</p>}
      <p className={`subheading ${styles.note}`} data-testid="payables-repayable">
        تقدر تردّ لنفسك الآن {m(repayable)} من الخزنة. الردّ بيطلع من الخزنة زي أي تسوية، وممكن يكون جزئي.
      </p>

      {d.items.length === 0
        ? <Empty data-testid="payables-empty" title="مفيش مستحقات لسه. أي مصروف بتسجله «من برة الدرج» بيتسجل تلقائي إن المكان مدين لك بيه." />
        : <>
          {d.people.length > 1 && <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`} data-testid="payables-people" aria-label="مستحقات كل شخص">
            <thead><tr><th scope="col">الشخص</th><th scope="col">دفع</th><th scope="col">اترد له</th><th scope="col">فاضل له</th></tr></thead>
            <tbody>{d.people.map((p) => <tr key={p.payerId}>
              <td>{p.payerName || '—'}</td>
              <td className="admin-mono">{m(p.paid)}</td>
              <td className="admin-mono">{m(p.settled)}</td>
              <td className="admin-mono"><strong>{m(p.remaining)}</strong></td>
            </tr>)}</tbody>
          </table></div>}

          <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`} data-testid="payables-items" aria-label="المستحقات">
            <thead><tr>
              <th scope="col">اليوم</th><th scope="col">السبب</th><th scope="col">المبلغ</th>
              <th scope="col">اترد</th><th scope="col">فاضل</th><th scope="col">الردّ</th>
            </tr></thead>
            <tbody>{d.items.map((row) => <tr key={row.id} data-testid={`payable-${row.id}`} data-cancelled={row.isCancelled ? 'true' : undefined}>
              <td>{formatDay(row.incurredAt, timezone, digits)}</td>
              <td>{row.reason}{row.isCancelled && <span className="subheading"> — اتحسب غلط واتعكس، مش مستحق</span>}</td>
              <td className="admin-mono">{m(row.amount)}</td>
              <td className="admin-mono">{m(row.settled)}</td>
              <td className="admin-mono"><strong>{m(row.remaining)}</strong></td>
              <td>
                {row.isCancelled || row.remaining <= 0
                  ? <span className="subheading">{row.isCancelled ? 'ملغي' : 'اترد بالكامل'}</span>
                  : open === row.id
                    ? <div className={styles.repay}>
                      <label>المبلغ<input inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} data-testid="payable-amount" /></label>
                      <label>ملاحظة (اختياري)<input value={note} onChange={(e) => setNote(e.target.value)} data-testid="payable-note" /></label>
                      <div className={styles.repayActions}>
                        <button type="button" className="admin-secondary-button" onClick={() => setAmount(String(repayableNow(row.remaining, d.treasuryPool)))} data-testid="payable-all">كل اللي فاضل ({m(repayableNow(row.remaining, d.treasuryPool))})</button>
                        <button type="button" className="admin-primary-button" disabled={busy} onClick={() => void submit(row)} data-testid="payable-submit">{busy ? 'جارٍ الردّ…' : 'ردّ من الخزنة'}</button>
                        <button type="button" className="admin-secondary-button" disabled={busy} onClick={() => { setOpen(null); setMessage(null) }}>إلغاء</button>
                      </div>
                    </div>
                    : <button type="button" className="admin-secondary-button" onClick={() => startRepay(row)} data-testid="payable-start">ردّ من الخزنة</button>}
              </td>
            </tr>)}</tbody>
          </table></div>
        </>}

      {message && <p role={message.tone === 'good' ? 'status' : 'alert'} data-testid="payables-message">{message.text}<ErrorDetails text={message.details} /></p>}

      {d.settlements.length > 0 && <>
        <h2>الردود</h2>
        <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`} data-testid="payables-settlements" aria-label="الردود">
          <thead><tr><th scope="col">اليوم</th><th scope="col">المبلغ</th><th scope="col">خرج من</th></tr></thead>
          <tbody>{d.settlements.map((s) => <tr key={s.id}>
            <td>{formatDay(s.paidAt, timezone, digits)}</td>
            <td className="admin-mono">{m(s.amount)}</td>
            <td>{s.cashTransactionId ? 'درج الشيفت المفتوح' : 'خزنة المكان (الشيفت مقفول)'}</td>
          </tr>)}</tbody>
        </table></div>
      </>}

      <p className={`subheading ${styles.note}`}>
        المستحقات بتبدأ من يوم الموافقة على التصميم. اللي دفعته قبل كده مش محسوب هنا. ولو عكست مصروف مدفوع من جيبك بعد ما اترد منه حاجة، العكس بيترفض لحد ما ترجع الردّ الأول، عشان المستحق مينزلش تحت الصفر.
      </p>
    </>}
  </div>
}
