'use client'

import { useState } from 'react'
import { itemDescriptionLabel } from '@/lib/labels'
import type { ApiSale, ApiSaleGaming } from '@/lib/ghost-api'

export type InvoiceFormat = 'thermal' | 'a5'
const KEY = 'ghost-invoice-format'
const num = (value: number) => new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)
const stamp = (iso: string) => new Date(iso).toLocaleString('ar-EG-u-nu-latn', { dateStyle: 'medium', timeStyle: 'short' })
const clock = (iso: string) => new Date(iso).toLocaleTimeString('ar-EG-u-nu-latn', { hour: '2-digit', minute: '2-digit' })
const hhmm = (seconds: number) => { const m = Math.round(seconds / 60); return `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}` }
const MODE: Record<string, string> = { Single: 'فردي', Multi: 'متعدد' }
const STATUS: Record<string, string> = { Refunded: 'مستردة', Voided: 'ملغاة' }

/** Which paper the cashier prints on. Remembered on this device. */
export function useInvoiceFormat(): [InvoiceFormat, (f: InvoiceFormat) => void] {
  const [format, setFormat] = useState<InvoiceFormat>(() => { try { return typeof window !== 'undefined' && window.localStorage.getItem(KEY) === 'a5' ? 'a5' : 'thermal' } catch { return 'thermal' } })
  return [format, (f) => { setFormat(f); try { window.localStorage.setItem(KEY, f) } catch { /* not remembered */ } }]
}

export function InvoiceFormatPicker({ format, onChange }: { format: InvoiceFormat; onChange: (f: InvoiceFormat) => void }) {
  return <label className="invoice-format no-print">حجم الورق
    <select value={format} onChange={(e) => onChange(e.target.value as InvoiceFormat)}>
      <option value="thermal">إيصال 80 مم</option>
      <option value="a5">A5</option>
    </select></label>
}

const Row = ({ k, v, strong = false }: { k: string; v: string; strong?: boolean }) => <div className={strong ? 'invoice-row strong' : 'invoice-row'}><span>{k}</span><b>{v}</b></div>

/** The printed invoice. Every figure is the server's; the only sum made here is the products subtotal, shown for reading. */
export function InvoiceSheet({ sale, cashierName, isCopy = false, gaming = null, format = 'thermal' }: { sale: ApiSale; cashierName?: string; isCopy?: boolean; gaming?: ApiSaleGaming | null; format?: InvoiceFormat }) {
  const playLine = sale.items.find((i) => i.itemType === 'Gaming')
  const products = sale.items.filter((i) => i.itemType !== 'Gaming')
  const productsTotal = products.reduce((sum, i) => sum + i.lineTotal, 0)
  const segments = gaming?.segments ?? []
  return <section className={`print-only invoice-sheet fmt-${format}`} dir="rtl" aria-label="الفاتورة" data-testid="invoice-sheet">
    <style>{`@media print{@page{size:${format === 'thermal' ? '80mm auto' : 'A5'};margin:0}}`}</style>
    <header className="invoice-head">
      <span className="invoice-mark" aria-hidden="true"><svg viewBox="0 0 24 24" width="26" height="26" fill="currentColor"><path d="M12 2C7.6 2 4.5 5.4 4.5 9.7V21l2.4-2 2.4 2 2.7-2 2.7 2 2.4-2 2.4 2V9.7C19.5 5.4 16.4 2 12 2Zm-3 8.3a1.6 1.6 0 1 1 0 3.2 1.6 1.6 0 0 1 0-3.2Zm6 0a1.6 1.6 0 1 1 0 3.2 1.6 1.6 0 0 1 0-3.2Z" /></svg></span>
      <strong>GHOST</strong><small>صالة الألعاب</small>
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
        <Row k="المدة (ساعة:دقيقة)" v={hhmm(g.billableSeconds)} />
        <Row k="نوع اللعب" v={MODE[g.playType] ?? g.playType} />
        <Row k="سعر الساعة" v={`${num(g.hourlyRate)} ج.م`} />
      </div>)}
      <Row k="إجمالي اللعب" v={`${num(playLine.lineTotal)} ج.م`} strong />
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
    <div className="invoice-due"><span>المطلوب</span><b data-testid="invoice-total">{num(sale.total)} ج.م</b></div>
    <footer className="invoice-foot"><strong>شكرًا لزيارتكم</strong><span>نتمنى لكم وقتًا ممتعًا</span></footer>
  </section>
}
