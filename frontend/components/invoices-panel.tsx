'use client'

import { formatMoney as money } from '@/lib/money'
import { useEffect, useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { getCurrentShift, listSales, printInvoice, refundSale, type ApiSale, type ApiSaleGaming } from '@/lib/ghost-api'
import { InvoiceSheet } from '@/components/invoice-sheet'
import { useConfirm } from '@/components/confirm-dialog'

const when = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short' })
const statusAr: Record<string, string> = { Paid: 'مدفوعة', Refunded: 'مستردة', Voided: 'ملغاة', Draft: 'مسودة', Pending: 'معلقة' }

/** Invoice list (Staff see their own, Admin all). Admin can refund a whole invoice: needs a reason and an open shift; the cash leaves that shift. */
export function InvoicesPanel({ token, isAdmin }: { token: string; isAdmin: boolean }) {
  const confirm = useConfirm()
  const [sales, setSales] = useState<ApiSale[]>([])
  const [openShiftId, setOpenShiftId] = useState<string | null>(null)
  const [reasons, setReasons] = useState<Record<string, string>>({})
  const [toStock, setToStock] = useState<Record<string, boolean>>({})
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [key, setKey] = useState(0)
  const [loaded, setLoaded] = useState(false)
  const [printed, setPrinted] = useState<{ sale: ApiSale; isCopy: boolean; gaming: ApiSaleGaming | null } | null>(null)
  const [printingId, setPrintingId] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    Promise.all([listSales(token), getCurrentShift(token)])
      .then(([list, shift]) => { if (!cancelled) { setSales(list); setOpenShiftId(shift && shift.status === 'Open' ? shift.id : null); setLoaded(true) } })
      .catch((e: unknown) => { if (!cancelled) { setError(e instanceof Error ? e.message : 'تعذر تحميل الفواتير.'); setLoaded(true) } })
    return () => { cancelled = true }
  }, [token, key])

  async function refund(sale: ApiSale) {
    setError(''); setMessage('')
    const reason = (reasons[sale.id] ?? '').trim()
    if (!openShiftId) { setError('افتح شيفت أولًا. الاسترداد يخرج من الشيفت المفتوحة.'); return }
    if (reason.length < 3) { setError('اكتب سبب الاسترداد (إجباري).'); return }
    if (!(await confirm({ title: 'استرداد فاتورة', danger: true, confirmLabel: 'استرداد', message: `استرداد الفاتورة ${sale.invoiceNumber} كاملة بمبلغ ${money(sale.total)} نقدًا من الدرج؟ الاسترداد للفاتورة بالكامل وليس جزئيًا.${toStock[sale.id] ? '\nسيتم إرجاع الأصناف للمخزون بناءً على تأكيدك أنها استُلمت وصالحة للبيع.' : '\nلن يتم إرجاع شيء للمخزون.'}` }))) return
    setBusy(sale.id)
    try {
      await refundSale(token, sale.id, { reason, returnToStock: toStock[sale.id] === true })
      setMessage(`تم استرداد الفاتورة ${sale.invoiceNumber}.`)
      setKey((k) => k + 1)
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر الاسترداد.') }
    finally { setBusy(null) }
  }

  /** Prints the invoice again. The server decides original or copy and records every print. */
  async function reprint(sale: ApiSale) {
    if (printingId) return
    setError(''); setMessage(''); setPrintingId(sale.id)
    try {
      const r = await printInvoice(token, sale.id)
      setPrinted({ sale: r.sale, isCopy: r.isCopy, gaming: r.gaming ?? null })
      setTimeout(() => {
        document.body.classList.add('receipt-printing')
        window.addEventListener('afterprint', () => document.body.classList.remove('receipt-printing'), { once: true })
        window.print()
      }, 50)
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر تسجيل الطباعة.') }
    finally { setPrintingId(null) }
  }

  return (
    <section className="panel" aria-label="الفواتير">
      <div className="panel-heading"><div><h2>الفواتير</h2><p>{isAdmin ? 'كل الفواتير' : 'فواتيرك'}</p></div></div>
      {error && <Alert variant="warning">{error}</Alert>}
      {message && <Alert variant="success">{message}</Alert>}
      {!loaded ? <p className="subheading" aria-live="polite">جاري تحميل الفواتير…</p> : sales.length === 0 ? (error ? null : <p className="subheading">لا توجد فواتير.</p>) : sales.map((s) => (
        <div key={s.id} style={{ display: 'flex', gap: 10, flexWrap: 'wrap', alignItems: 'center', padding: '8px 0', borderBottom: '1px solid var(--border, #ddd)' }}>
          <strong>{s.invoiceNumber}</strong><span>{statusAr[s.status] ?? s.status}</span>{isAdmin && <span>{money(s.total)}</span>}<span>{when(s.createdAt)}</span>
          {s.status === 'Paid' && <button type="button" disabled={printingId === s.id} onClick={() => void reprint(s)}>طباعة نسخة</button>}
          {isAdmin && s.status === 'Paid' && (
            <>
              <input placeholder="سبب الاسترداد (إجباري)" value={reasons[s.id] ?? ''} onChange={(e) => setReasons((p) => ({ ...p, [s.id]: e.target.value }))} maxLength={300} aria-label="سبب الاسترداد" />
              <label><input type="checkbox" checked={toStock[s.id] === true} onChange={(e) => setToStock((p) => ({ ...p, [s.id]: e.target.checked }))} /> تم استلام البضاعة فعليًا وهي صالحة للبيع، أرجعها للمخزون</label>
              <span className="subheading">الاسترداد للفاتورة كاملة وليس جزئيًا لكل منتج. الافتراضي: لا يرجع شيء للمخزون.</span>
              <button type="button" disabled={busy === s.id} onClick={() => void refund(s)}>استرداد</button>
            </>
          )}
        </div>
      ))}
      {printed && <InvoiceSheet sale={printed.sale} isCopy={printed.isCopy} gaming={printed.gaming} />}
    </section>
  )
}
