'use client'

import { useMemo, useState } from 'react'
import { recordedDayInstant } from '@/lib/venue-day'
import { Status, useLoad, when } from '@/components/admin-common'
import { DateField } from '@/components/date-field'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import {
  getSupplierAccount,
  getSupplierBalances,
  recordSupplierPayment,
  reverseSupplierPayment,
  type SupplierAccount,
} from '@/lib/api-suppliers'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string; name?: string }

const dayInput = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`

/**
 * Supplier money: what is still owed on credit receipts, recording a payment (drawer or outside), and reversing a mistake.
 * Admin only, matching the API policy: staff receive stock, the admin decides what leaves the shop.
 */
/** A supplier balance below zero is money paid in advance, not a debt with a minus sign in front of it. */
function balanceLabel(balance: number, m: (v: number) => string): string {
  return balance < 0 ? `مدفوع مقدمًا ${m(-balance)}` : m(balance)
}

function outstandingLabel(total: number, m: (v: number) => string): string {
  return total < 0 ? `إجمالي المدفوع مقدمًا: ${m(-total)}` : `إجمالي المستحق: ${m(total)}`
}
export function AdminSupplierPayments({ token, digits, timezone, name }: Props) {
  const [pickedName, setPickedName] = useState(name ?? '')
  const active = name ?? pickedName
  const [amount, setAmount] = useState('')
  const [paidOn, setPaidOn] = useState(() => dayInput(new Date()))
  const [source, setSource] = useState<'Drawer' | 'Outside' | 'Treasury'>('Drawer')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const [reverseId, setReverseId] = useState('')
  const [reverseReason, setReverseReason] = useState('')
  const [tick, setTick] = useState(0)

  const balances = useLoad(() => getSupplierBalances(token), [token, tick])
  // Only suppliers with on-credit receipts have an account; asking for any other name would 404 on every page load.
  const known = !!active && (balances.data?.items ?? []).some((i) => i.name === active)
  const account = useLoad<SupplierAccount | null>(
    () => (known ? getSupplierAccount(token, active) : Promise.resolve(null)),
    [token, active, known, tick])

  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number) => formatDigits(new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v), digits)
  const rows = useMemo(() => (balances.data?.items ?? []).slice().sort((a, b) => b.balance - a.balance), [balances.data])
  const acct = account.data

  async function submit(e: React.FormEvent) {
    e.preventDefault()
    setError(''); setErrorDetails(undefined)
    const value = Number(amount)
    if (!active) { setError('اختر المورد أولًا.'); return }
    if (!Number.isFinite(value) || value <= 0) { setError('أدخل مبلغًا أكبر من صفر.'); return }
    setBusy(true)
    try {
      const res = await recordSupplierPayment(token, {
        supplierName: active,
        amount: value,
        paidAt: recordedDayInstant(paidOn, timezone),
        source,
        note: note.trim() || null,
      })
      toast.success(`تم تسجيل ${m(res.amount)} لـ ${res.supplierName}. المتبقي بعد السداد: ${m(res.supplierBalanceAfter)}`)
      setAmount(''); setNote('')
      setTick((t) => t + 1)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر تسجيل السداد.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  async function reverse(id: string) {
    setError(''); setErrorDetails(undefined)
    if (!reverseReason.trim()) { setError('اكتب سبب عكس السداد.'); return }
    setBusy(true)
    try {
      await reverseSupplierPayment(token, id, reverseReason.trim())
      toast.success('تم عكس السداد ورجع المبلغ للحساب.')
      setReverseId(''); setReverseReason('')
      setTick((t) => t + 1)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر عكس السداد.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  return <div className="panel" data-testid="supplier-payments">
    <div className="panel-heading">
      <div>
        <h2>المستحقات والمدفوعات</h2>
        <p>الفواتير الآجلة تُسجَّل عند التوريد، وهنا يُسجَّل ما دُفع للمورد. الدفع من الدرج يخصم من النقدية، والدفع من خارج الدرج لا يمسّ الدرج.</p>
      </div>
      {balances.data && <strong className="admin-mono" data-testid="supplier-total-balance">{outstandingLabel(balances.data.totalBalance, m)}</strong>}
    </div>

    <Status loading={balances.loading} error={balances.error} errorDetails={balances.errorDetails} />
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}

    {!name && rows.length > 0 && <div className="admin-table-scroll" style={{ marginBottom: 16 }}>
      <table className="admin-data-table">
        <thead><tr>
          <th scope="col">المورد</th><th scope="col">آجل</th><th scope="col">مدفوع</th><th scope="col">المستحق</th><th scope="col">سدادات</th><th scope="col">آخر سداد</th><th scope="col"></th>
        </tr></thead>
        <tbody>{rows.map((x) => <tr key={x.name} data-testid="supplier-balance-row">
          <td><strong>{x.name}</strong></td>
          <td className="admin-mono">{m(x.purchasedOnCredit)}</td>
          <td className="admin-mono">{m(x.paid)}</td>
          <td className="admin-mono"><strong style={{ color: x.balance > 0 ? 'var(--red-text, #b42318)' : undefined }}>{balanceLabel(x.balance, m)}</strong></td>
          <td className="admin-mono">{n(x.paymentCount)}</td>
          <td>{x.lastPaymentAt ? when(x.lastPaymentAt, timezone) : '—'}</td>
          <td><button type="button" className="admin-secondary-button" onClick={() => { setPickedName(x.name); setError(''); setErrorDetails(undefined) }}>{active === x.name ? 'مختار' : 'اختيار'}</button></td>
        </tr>)}</tbody>
      </table>
    </div>}

    {rows.length === 0 && !balances.loading && <p>لا توجد فواتير آجلة على الموردين.</p>}

    {active && balances.data && !known && <p>لا توجد فواتير آجلة على {active}، فلا يوجد حساب للمورد بعد.</p>}

    {active && known && <>
      {acct && <div className="admin-stat-grid admin-stat-grid--three" style={{ marginBottom: 12 }}>
        <div className="admin-stat-card ui-card"><p>المورد</p><strong style={{ fontSize: 16 }}>{acct.summary.name}</strong><p>فاتورة آجلة: {n(acct.summary.creditReceiptCount)}</p></div>
        <div className="admin-stat-card ui-card"><p>{acct.summary.balance < 0 ? 'مدفوع مقدمًا' : 'المستحق الآن'}</p><strong className="admin-mono" data-testid="supplier-account-balance">{balanceLabel(acct.summary.balance, m)}</strong><p>آجل {m(acct.summary.purchasedOnCredit)} · مدفوع {m(acct.summary.paid)}</p></div>
        <div className="admin-stat-card ui-card"><p>عدد السدادات</p><strong className="admin-mono">{n(acct.summary.paymentCount)}</strong><p>{acct.summary.lastPaymentAt ? when(acct.summary.lastPaymentAt, timezone) : 'لا يوجد سداد بعد'}</p></div>
      </div>}

      <form className="admin-table-tools no-print" onSubmit={submit} aria-label="تسجيل سداد لمورد">
        <label className="admin-filter">المبلغ (ج.م) <input type="number" min="0.01" step="0.01" value={amount} onChange={(e) => setAmount(e.target.value)} aria-label="مبلغ السداد" /></label>
        <DateField label="التاريخ" ariaLabel="تاريخ السداد" value={paidOn} timezone={timezone} digits={digits} onChange={setPaidOn} />
        <label className="admin-filter">من أين <select value={source} onChange={(e) => setSource(e.target.value === 'Outside' ? 'Outside' : e.target.value === 'Treasury' ? 'Treasury' : 'Drawer')} aria-label="مصدر السداد">
          <option value="Drawer">من درج الشيفت المفتوح</option>
          <option value="Outside">من برة (جيب المالك / بنك)</option>
          <option value="Treasury">من الخزنة المحصّلة</option>
        </select></label>
        <label className="admin-filter">ملاحظة <input value={note} onChange={(e) => setNote(e.target.value)} aria-label="ملاحظة السداد" placeholder="اختياري" /></label>
        <button type="submit" className="admin-primary-button" disabled={busy}>{busy ? 'جارٍ الحفظ' : 'تسجيل السداد'}</button>
      </form>

      <h3 style={{ marginTop: 16 }}>سدادات {active}</h3>
      {account.loading && <p>جارٍ التحميل…</p>}
      {acct && acct.payments.length === 0 && <p>لا توجد سدادات مسجلة لهذا المورد.</p>}
      {acct && acct.payments.length > 0 && <div className="admin-table-scroll">
        <table className="admin-data-table">
          <thead><tr>
            <th scope="col">التاريخ</th><th scope="col">المبلغ</th><th scope="col">المصدر</th><th scope="col">ملاحظة</th><th scope="col">سجّله</th><th scope="col"></th>
          </tr></thead>
          <tbody>{acct.payments.map((p) => <tr key={p.id} data-testid="supplier-payment-row">
            <td>{when(p.paidAt, timezone)}</td>
            <td className="admin-mono">{m(p.amount)}</td>
            <td>{p.isReversal ? 'عكس' : p.source === 'Drawer' ? 'من الدرج' : p.source === 'Treasury' ? 'من الخزنة' : 'من برة'}</td>
            <td>{p.note || '—'}</td>
            <td>{p.createdByName || '—'}</td>
            <td>{p.isReversal ? '—' : reverseId === p.id
              ? <span className="admin-table-tools"><input value={reverseReason} onChange={(e) => setReverseReason(e.target.value)} placeholder="سبب العكس" aria-label="سبب عكس السداد" /><button type="button" className="admin-secondary-button" disabled={busy} onClick={() => void reverse(p.id)}>تأكيد</button><button type="button" className="admin-secondary-button" onClick={() => { setReverseId(''); setReverseReason('') }}>إلغاء</button></span>
              : <button type="button" className="admin-secondary-button" onClick={() => { setReverseId(p.id); setReverseReason('') }}>عكس</button>}</td>
          </tr>)}</tbody>
        </table>
      </div>}
    </>}
  </div>
}
