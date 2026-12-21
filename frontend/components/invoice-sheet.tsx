'use client'

import { RECEIPT_CHEER } from '@/lib/receipt-copy'
import { itemDescriptionLabel } from '@/lib/labels'
import type { ApiSale, ApiSaleGaming } from '@/lib/ghost-api'
import { sumMoney } from '@/lib/money-sum'
import { ReceiptBlock, ReceiptDue, ReceiptFoot, ReceiptHead, ReceiptId, ReceiptRow } from '@/components/receipt-parts'

const num = (value: number) => new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)
const stamp = (iso: string) => formatDayTime(iso, VENUE_TZ)
const clock = (iso: string) => formatClock(iso, VENUE_TZ)
import { mmss, playedSeconds } from '@/lib/duration'
import { formatClock, formatDayTime, VENUE_TZ } from '@/lib/dates'
const MODE: Record<string, string> = { Single: 'فردي', Multi: 'مالتي', Movie: 'فيلم' }
const STATUS: Record<string, string> = { Refunded: 'مستردة', Voided: 'ملغاة' }

/**
 * The printed invoice. Every figure is the server's; the only sum made here is the products subtotal, shown for reading.
 *
 * The design is a ticket, not a form: one solid black masthead carrying the mark and the wordmark, the invoice number
 * as the second-largest thing on the paper, dotted leaders joining each label to its figure, a fixed four-column table,
 * and the amount due reversed out of black so it is the last thing the eye reaches. Two tones only, because that is all
 * a thermal head has, and no rule is a gradient or a shadow that a 203 dpi head would dither into mud.
 */
export function InvoiceSheet({ sale, cashierName, isCopy = false, gaming = null }: { sale: ApiSale; cashierName?: string; isCopy?: boolean; gaming?: ApiSaleGaming | null }) {
  const playLine = sale.items.find((i) => i.itemType === 'Gaming')
  const products = sale.items.filter((i) => i.itemType !== 'Gaming')
  const productsTotal = sumMoney(products.map((i) => i.lineTotal))
  const segments = gaming?.segments ?? []
  return <section className="print-only invoice-sheet" dir="rtl" aria-label="الفاتورة" data-testid="invoice-sheet">
    <ReceiptHead />
    <ReceiptId number={sale.invoiceNumber} badges={[isCopy && 'نسخة', STATUS[sale.status]]} />
    <div className="invoice-block invoice-meta">
      <ReceiptRow k="التاريخ" v={stamp(sale.createdAt)} />
      {cashierName && <ReceiptRow k="الكاشير" v={cashierName} />}
      <ReceiptRow k="الدفع" v="نقدًا" />
    </div>
    {playLine && <ReceiptBlock title="وقت اللعب" testId="invoice-play">
      {segments.map((g, n) => <div key={n} className="invoice-seg">
        {g.deviceName && <ReceiptRow k="الجهاز" v={g.deviceName} strong />}
        <ReceiptRow k="بداية الوقت" v={clock(g.startedAt)} />
        <ReceiptRow k="نهاية الوقت" v={g.endedAt ? clock(g.endedAt) : '—'} />
        <ReceiptRow k="المدة (دقيقة:ثانية)" v={mmss(playedSeconds(g))} />
        <ReceiptRow k="نوع اللعب" v={MODE[g.playType] ?? g.playType} />
        <ReceiptRow k="سعر الساعة" v={`${num(g.hourlyRate)} ج.م`} />
      </div>)}
      <ReceiptRow k="إجمالي اللعب" v={`${num(playLine.lineTotal)} ج.م`} strong />
    </ReceiptBlock>}
    {products.length > 0 && <ReceiptBlock title="المشروبات والمنتجات" testId="invoice-products">
      <table className="invoice-table">
        <thead><tr><th scope="col">الصنف</th><th scope="col">العدد</th><th scope="col">السعر</th><th scope="col">الإجمالي</th></tr></thead>
        <tbody>{products.map((i, n) => <tr key={n}><td>{itemDescriptionLabel(i.description)}</td><td>{i.quantity}</td><td>{num(i.unitPrice)}</td><td>{num(i.lineTotal)}</td></tr>)}</tbody>
      </table>
      <ReceiptRow k="إجمالي المنتجات" v={`${num(productsTotal)} ج.م`} strong />
    </ReceiptBlock>}
    {sale.discountAmount > 0 && <div className="invoice-block invoice-discount"><ReceiptRow k="الخصم" v={`− ${num(sale.discountAmount)} ج.م`} /></div>}
    {RECEIPT_CHEER && <p className="invoice-cheer" data-testid="invoice-cheer">{RECEIPT_CHEER}</p>}
    <ReceiptDue amount={`${num(sale.total)} ج.م`} />
    <ReceiptFoot />
  </section>
}
