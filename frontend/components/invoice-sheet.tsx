'use client'

import { GhostMarkReceipt } from '@/components/ghost-mark-receipt'
import { RECEIPT_CHEER } from '@/lib/receipt-copy'
import { itemDescriptionLabel } from '@/lib/labels'
import type { ApiSale, ApiSaleGaming } from '@/lib/ghost-api'
import { sumMoney } from '@/lib/money-sum'

const num = (value: number) => new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)
const stamp = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short' })
const clock = (iso: string) => new Date(iso).toLocaleTimeString('ar-EG-u-nu-latn', { hour: '2-digit', minute: '2-digit' })
import { mmss, playedSeconds } from '@/lib/duration'
const MODE: Record<string, string> = { Single: 'فردي', Multi: 'متعدد', Movie: 'فيلم' }
const STATUS: Record<string, string> = { Refunded: 'مستردة', Voided: 'ملغاة' }

const Row = ({ k, v, strong = false }: { k: string; v: string; strong?: boolean }) => <div className={strong ? 'invoice-row strong' : 'invoice-row'}><span>{k}</span><b>{v}</b></div>

/** The printed invoice. Every figure is the server's; the only sum made here is the products subtotal, shown for reading. */
export function InvoiceSheet({ sale, cashierName, isCopy = false, gaming = null }: { sale: ApiSale; cashierName?: string; isCopy?: boolean; gaming?: ApiSaleGaming | null }) {
  const playLine = sale.items.find((i) => i.itemType === 'Gaming')
  const products = sale.items.filter((i) => i.itemType !== 'Gaming')
  const productsTotal = sumMoney(products.map((i) => i.lineTotal))
  const segments = gaming?.segments ?? []
  return <section className="print-only invoice-sheet" dir="rtl" aria-label="الفاتورة" data-testid="invoice-sheet">
    <style>{'@media print{@page{size:80mm 297mm;margin:0}}'}</style>
    <header className="invoice-head">
      <span className="invoice-mark" aria-hidden="true"><GhostMarkReceipt size={38} /></span>
      <strong>GHOST</strong>
      <span className="invoice-ar">جوست</span>
    </header>
    <div className="invoice-id">
      <span>فاتورة <b dir="ltr">{sale.invoiceNumber}</b></span>
      {isCopy && <em>نسخة</em>}{STATUS[sale.status] && <em>{STATUS[sale.status]}</em>}
    </div>
    <div className="invoice-block">
      <Row k="التاريخ" v={stamp(sale.createdAt)} />
      {cashierName && <Row k="الكاشير" v={cashierName} />}
      <Row k="الدفع" v="نقدًا" />
    </div>
    {playLine && <div className="invoice-block" data-testid="invoice-play">
      <h3>وقت اللعب</h3>
      {segments.map((g, n) => <div key={n} className="invoice-seg">
        {g.deviceName && <Row k="الجهاز" v={g.deviceName} strong />}
        <Row k="بداية الوقت" v={clock(g.startedAt)} />
        <Row k="نهاية الوقت" v={g.endedAt ? clock(g.endedAt) : '—'} />
        <Row k="المدة (دقيقة:ثانية)" v={mmss(playedSeconds(g))} />
        <Row k="نوع اللعب" v={MODE[g.playType] ?? g.playType} />
        <Row k="سعر الساعة" v={`${num(g.hourlyRate)} ج.م`} />
      </div>)}
      <Row k="إجمالي اللعب" v={`${num(playLine.lineTotal)} ج.م`} strong />
      <p className="invoice-note" data-testid="invoice-play-rule">الوقت يُحسب بالثانية على سعر الساعة، ويُقرَّب إجمالي اللعب لأقرب جنيه (النصف جنيه فأكثر يُقرَّب لأعلى، وأقل من نصف جنيه يُنزَّل).</p>
    </div>}
    {products.length > 0 && <div className="invoice-block" data-testid="invoice-products">
      <h3>المشروبات والمنتجات</h3>
      <table className="invoice-table">
        <thead><tr><th scope="col">الصنف</th><th scope="col">العدد</th><th scope="col">السعر</th><th scope="col">الإجمالي</th></tr></thead>
        <tbody>{products.map((i, n) => <tr key={n}><td>{itemDescriptionLabel(i.description)}</td><td>{i.quantity}</td><td>{num(i.unitPrice)}</td><td>{num(i.lineTotal)}</td></tr>)}</tbody>
      </table>
      <Row k="إجمالي المنتجات" v={`${num(productsTotal)} ج.م`} strong />
    </div>}
    {sale.discountAmount > 0 && <div className="invoice-block"><Row k="الخصم" v={`− ${num(sale.discountAmount)} ج.م`} /></div>}
    {RECEIPT_CHEER && <p className="invoice-cheer" data-testid="invoice-cheer">{RECEIPT_CHEER}</p>}
    <div className="invoice-due"><span>المطلوب</span><b data-testid="invoice-total">{num(sale.total)} ج.م</b></div>
    <footer className="invoice-foot"><strong>شكرًا لاختياركم GHOST</strong><span>نسعد بخدمتكم دائمًا</span></footer>
  </section>
}
