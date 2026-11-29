import { itemDescriptionLabel } from '@/lib/labels'
import type { ApiSale } from '@/lib/ghost-api'

const money = (value: number) => `${new Intl.NumberFormat('en-US', { minimumFractionDigits: 0, maximumFractionDigits: 2 }).format(value)} ج.م`
const stamp = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'long', timeStyle: 'short' })
const STATUS: Record<string, string> = { Paid: 'مدفوعة', Refunded: 'مستردة', Voided: 'ملغاة' }

/** The printed invoice. Shows only what the sale holds; every figure comes from the server and nothing is recalculated here. */
export function InvoiceSheet({ sale, cashierName, isCopy = false }: { sale: ApiSale; cashierName?: string; isCopy?: boolean }) {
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
    <div className="invoice-totals">
      <p><span>المجموع</span><span>{money(sale.subtotal)}</span></p>
      {sale.discountAmount > 0 && <p><span>الخصم</span><span>− {money(sale.discountAmount)}</span></p>}
      <p className="invoice-grand"><span>الإجمالي</span><span data-testid="invoice-total">{money(sale.total)}</span></p>
      <p><span>المدفوع نقدًا</span><span>{money(sale.paidTotal)}</span></p>
    </div>
    <footer className="invoice-foot"><strong>شكرًا لزيارتكم</strong><span>نتمنى لكم وقتًا ممتعًا</span></footer>
  </section>
}
