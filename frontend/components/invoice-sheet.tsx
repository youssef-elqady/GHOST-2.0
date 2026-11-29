import { itemDescriptionLabel } from '@/lib/labels'
import type { ApiSale, ApiSaleGaming } from '@/lib/ghost-api'

const money = (value: number) => `${new Intl.NumberFormat('en-US', { minimumFractionDigits: 0, maximumFractionDigits: 2 }).format(value)} ج.م`
const stamp = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'long', timeStyle: 'short' })
const clock = (iso: string) => new Date(iso).toLocaleTimeString('ar-EG-u-nu-latn', { hour: '2-digit', minute: '2-digit' })
const span = (seconds: number) => { const m = Math.round(seconds / 60); const h = Math.floor(m / 60); const r = m % 60; return h > 0 ? `${h} ساعة${r ? ` و ${r} دقيقة` : ''}` : `${r} دقيقة` }
const STATUS: Record<string, string> = { Paid: 'مدفوعة', Refunded: 'مستردة', Voided: 'ملغاة' }

/** The printed invoice. Shows only what the sale holds; every figure comes from the server and nothing is recalculated here. */
export function InvoiceSheet({ sale, cashierName, isCopy = false, gaming = null }: { sale: ApiSale; cashierName?: string; isCopy?: boolean; gaming?: ApiSaleGaming | null }) {
  return <section className="print-only invoice-sheet" dir="rtl" aria-label="الفاتورة" data-testid="invoice-sheet">
    <header className="invoice-head">
      <div className="invoice-brand"><span className="invoice-mark">G</span><div><strong>GHOST</strong><small>صالة الألعاب</small></div></div>
      <div className="invoice-title"><h2>فاتورة</h2>{isCopy && <span className="invoice-copy">نسخة</span>}{sale.status !== 'Paid' && STATUS[sale.status] && <span className="invoice-copy">{STATUS[sale.status]}</span>}</div>
    </header>
    <dl className="invoice-meta">
      <div><dt>رقم الفاتورة</dt><dd dir="ltr">{sale.invoiceNumber}</dd></div>
      <div><dt>التاريخ والوقت</dt><dd>{stamp(sale.createdAt)}</dd></div>
      {cashierName && <div><dt>الكاشير</dt><dd>{cashierName}</dd></div>}
      <div><dt>طريقة الدفع</dt><dd>نقدًا</dd></div>
    </dl>
    <table className="invoice-table">
      <thead><tr><th scope="col">البند</th><th scope="col">الكمية</th><th scope="col">السعر</th><th scope="col">الإجمالي</th></tr></thead>
      <tbody>{sale.items.map((i, n) => <tr key={n}><td>{itemDescriptionLabel(i.description)}</td><td>{i.quantity}</td><td>{money(i.unitPrice)}</td><td>{money(i.lineTotal)}</td></tr>)}</tbody>
    </table>
    {gaming && gaming.segments.length > 0 && <div className="invoice-play" data-testid="invoice-play">
      <h3>تفاصيل وقت اللعب</h3>
      <table className="invoice-table"><thead><tr><th scope="col">الجهاز</th><th scope="col">من</th><th scope="col">إلى</th><th scope="col">المدة</th><th scope="col">السعر / ساعة</th></tr></thead>
        <tbody>{gaming.segments.map((g, n) => <tr key={n}><td>{g.deviceName}</td><td>{clock(g.startedAt)}</td><td>{g.endedAt ? clock(g.endedAt) : '—'}</td><td>{span(g.billableSeconds)}</td><td>{money(g.hourlyRate)}</td></tr>)}</tbody></table>
      <p className="invoice-play-total"><span>إجمالي مدة اللعب المحتسبة</span><span>{span(gaming.billableSeconds)}</span></p>
    </div>}
    <div className="invoice-totals">
      <p><span>المجموع</span><span>{money(sale.subtotal)}</span></p>
      {sale.discountAmount > 0 && <p><span>الخصم</span><span>− {money(sale.discountAmount)}</span></p>}
      <p className="invoice-grand"><span>الإجمالي</span><span data-testid="invoice-total">{money(sale.total)}</span></p>
      <p><span>المدفوع نقدًا</span><span>{money(sale.paidTotal)}</span></p>
    </div>
    <footer className="invoice-foot"><strong>شكرًا لزيارتكم</strong><span>نتمنى لكم وقتًا ممتعًا</span></footer>
  </section>
}
