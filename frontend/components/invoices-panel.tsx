'use client'

import { invoiceFlag, invoiceFlagLabel } from '@/lib/invoice-flags'
import { applyReceiptPageSize } from '@/lib/print-page'
import { itemDescriptionLabel } from '@/lib/labels'
import { formatMoney as money } from '@/lib/money'
import { useEffect, useState } from 'react'
import { Drawer, DrawerMore } from '@/components/drawer'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { Alert } from '@/components/ui/alert'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { getCurrentShift, listSales, printInvoice, refundSale, type ApiSale, type ApiSaleGaming } from '@/lib/ghost-api'
import { InvoiceSheet } from '@/components/invoice-sheet'
import { useConfirm } from '@/components/confirm-dialog'
import { formatDayTime, VENUE_TZ } from '@/lib/dates'

const when = (iso: string) => formatDayTime(iso, VENUE_TZ)
const statusAr: Record<string, string> = { Paid: 'مدفوعة', Refunded: 'مستردة', Voided: 'ملغاة', Draft: 'مسودة', Pending: 'معلقة' }

/** Invoice list (Staff see their own, Admin all). Admin can refund a whole invoice: needs a reason and an open shift; the cash leaves that shift. */
export function InvoicesPanel({ token, isAdmin }: { token: string; isAdmin: boolean }) {
  const confirm = useConfirm()
  const [sales, setSales] = useState<ApiSale[]>([])
  const [selectedId, setSelectedId] = useState<string | null>(null)
  // The instant the drawer was opened, kept in state so the render body never reads the clock (React purity, 21 Dec 2026).
  // The refund window is decided when the invoice is opened, which is also when the Admin reads it.
  const [openedAt, setOpenedAt] = useState(0)
  const [openShiftId, setOpenShiftId] = useState<string | null>(null)
  const [reasons, setReasons] = useState<Record<string, string>>({})
  const [toStock, setToStock] = useState<Record<string, boolean>>({})
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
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
    setError(''); setErrorDetails(undefined)
    const reason = (reasons[sale.id] ?? '').trim()
    if (!openShiftId) { setError('افتح شيفت أولًا. الاسترداد يخرج من الشيفت المفتوحة.'); return }
    if (reason.length < 3) { setError('اكتب سبب الاسترداد (إجباري).'); return }
    if (!isAdmin) { if (!(await confirm({ title: 'مرتجع', danger: true, confirmLabel: 'مرتجع', message: `مرتجع الفاتورة ${sale.invoiceNumber} كاملة؟ الأصناف ترجع للمخزون.` }))) return }
    else if (!(await confirm({ title: 'استرداد فاتورة', danger: true, confirmLabel: 'استرداد', message: `استرداد الفاتورة ${sale.invoiceNumber} كاملة بمبلغ ${money(sale.total)} نقدًا من الدرج؟ الاسترداد للفاتورة بالكامل وليس جزئيًا.${toStock[sale.id] ? '\nسيتم إرجاع الأصناف للمخزون بناءً على تأكيدك أنها استُلمت وصالحة للبيع.' : '\nلن يتم إرجاع شيء للمخزون.'}` }))) return
    setBusy(sale.id)
    try {
      await refundSale(token, sale.id, { reason, returnToStock: isAdmin ? toStock[sale.id] === true : true })
      toast.success(`تم استرداد الفاتورة ${sale.invoiceNumber}.`)
      setKey((k) => k + 1)
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر الاسترداد.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy(null) }
  }

  /** Prints the invoice again. The server decides original or copy and records every print. */
  async function reprint(sale: ApiSale) {
    if (printingId) return
    setError(''); setErrorDetails(undefined); setPrintingId(sale.id)
    try {
      const r = await printInvoice(token, sale.id)
      setPrinted({ sale: r.sale, isCopy: r.isCopy, gaming: r.gaming ?? null })
      setTimeout(() => {
        document.body.classList.add('receipt-printing')
        const restorePageSize = applyReceiptPageSize()
        window.addEventListener('afterprint', () => { document.body.classList.remove('receipt-printing'); restorePageSize() }, { once: true })
        window.print()
      }, 50)
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر تسجيل الطباعة.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setPrintingId(null) }
  }

  const selected = sales.find((sale) => sale.id === selectedId)
  return (
    <section className="panel" aria-label="الفواتير">
      <div className="panel-heading"><div><h2>الفواتير</h2><p>{isAdmin ? 'كل الفواتير' : 'فواتيرك'}</p></div></div>
      {!selected && error && <Alert variant="warning"><div>{error}<ErrorDetails text={errorDetails} /></div></Alert>}
      {!loaded ? <p className="subheading" aria-live="polite">جاري تحميل الفواتير…</p> : sales.length === 0 ? (error ? null : <Empty title="لا توجد فواتير" description="تظهر الفواتير هنا بعد إتمام البيع." />) : sales.map((s) => (
        <div key={s.id} className={`invoice-row${invoiceFlag(s) ? ` invoice-flag-${invoiceFlag(s)}` : ''}`}>
          <strong><bdi>{s.invoiceNumber}</bdi></strong><Badge tone={s.status === 'Paid' ? 'success' : ['Refunded', 'Voided'].includes(s.status) ? 'danger' : 'warning'}>{statusAr[s.status] ?? 'حالة غير معروفة'}</Badge>
          {(() => { const f = invoiceFlag(s); return <span className="invoice-flag-slot">{f ? <Badge tone="warning">{invoiceFlagLabel[f]}</Badge> : null}</span> })()}
          {isAdmin ? <span className="calm-device-rate">{money(s.total)}</span> : <time className="calm-device-rate" dateTime={s.createdAt}>{when(s.createdAt)}</time>}
          <Button variant="secondary" size="sm" onClick={() => { setOpenedAt(Date.now()); setSelectedId(s.id) }}>تفاصيل</Button>
        </div>
      ))}
      {selected && (() => {
        // His rule (3 Dec 2026, 22:13): a refund is for products only and only within five minutes of the sale, for the Admin too.
        const refundable = selected.items.every((i) => i.itemType === 'Product') && openedAt - new Date(selected.createdAt).getTime() <= 5 * 60_000
        const refundBlockedReason = selected.items.some((i) => i.itemType !== 'Product')
          ? 'الفاتورة فيها وقت لعب، ووقت اللعب مش بيترجع. الاسترجاع للمنتجات بس.'
          : 'عدّت ٥ دقايق على البيع، فمفيش استرجاع.'
        return <Drawer title={`فاتورة ${selected.invoiceNumber}`} onClose={() => setSelectedId(null)}>
        {error && <Alert variant="warning"><div>{error}<ErrorDetails text={errorDetails} /></div></Alert>}
        <dl className="calm-detail-list"><div><dt>الحالة</dt><dd>{statusAr[selected.status] ?? 'حالة غير معروفة'}</dd></div><div><dt>الوقت</dt><dd>{when(selected.createdAt)}</dd></div>{isAdmin && <div><dt>الإجمالي</dt><dd>{money(selected.total)}</dd></div>}{selected.status === 'Paid' && (selected.debtAmount ?? 0) > 0 && <div data-testid="invoice-debt-line"><dt>عليها دين</dt><dd>{money(selected.debtAmount ?? 0)}</dd></div>}</dl>
        {selected.status === 'Paid' && <Button variant="secondary" disabled={printingId === selected.id} onClick={() => void reprint(selected)}>طباعة نسخة</Button>}
        <DrawerMore>
          <div className="record-table-wrap"><table className="record-table" aria-label="بنود الفاتورة">
            <thead><tr><th scope="col">الصنف</th><th scope="col">الكمية</th></tr></thead>
            <tbody>{selected.items.map((item, i) => <tr key={i}>
              <td>{itemDescriptionLabel(item.description)}</td>
              <td className="num">{item.quantity}</td>
            </tr>)}</tbody>
          </table></div>
          {isAdmin && selected.status === 'Paid' && !refundable && <p className="subheading" data-testid="refund-not-allowed">{refundBlockedReason}</p>}
          {isAdmin && selected.status === 'Paid' && refundable && <div className="calm-device-fields">
            <label>سبب الاسترداد (إجباري)<input value={reasons[selected.id] ?? ''} onChange={(e) => setReasons((p) => ({ ...p, [selected.id]: e.target.value }))} maxLength={300} aria-label="سبب الاسترداد" /></label>
            <label><input type="checkbox" checked={toStock[selected.id] === true} onChange={(e) => setToStock((p) => ({ ...p, [selected.id]: e.target.checked }))} /> تم استلام البضاعة فعليًا وهي صالحة للبيع، أرجعها للمخزون</label>
            <p className="subheading">الاسترداد للفاتورة كاملة وليس جزئيًا لكل منتج. الافتراضي: لا يرجع شيء للمخزون.</p>
            <Button variant="danger" disabled={busy === selected.id} onClick={() => void refund(selected)}>استرداد</Button>
          </div>}
          {!isAdmin && selected.status === 'Paid' && refundable && <div className="calm-device-fields">
            <label>سبب المرتجع (إجباري)<input value={reasons[selected.id] ?? ''} onChange={(e) => setReasons((p) => ({ ...p, [selected.id]: e.target.value }))} maxLength={300} aria-label="سبب المرتجع" /></label>
            <Button variant="danger" disabled={busy === selected.id} onClick={() => void refund(selected)}>مرتجع</Button>
          </div>}
        </DrawerMore>
      </Drawer> })()}
      {printed && <InvoiceSheet sale={printed.sale} isCopy={printed.isCopy} gaming={printed.gaming} />}
    </section>
  )
}
