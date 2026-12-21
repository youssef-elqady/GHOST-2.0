'use client'

import { RECEIPT_CHEER } from '@/lib/receipt-copy'
import { ReceiptBlock, ReceiptDue, ReceiptFoot, ReceiptHead, ReceiptId, ReceiptRow } from '@/components/receipt-parts'

/**
 * The slip the shop prints from Admin -> Settings to pick a print profile.
 *
 * It is a sample, not a sale: the numbers are fixed and nothing is sent to the server, so trying profiles on the real
 * printer never touches money or stock. It is built from the same pieces as the real invoice (components/receipt-parts),
 * so what the owner sees on paper is what a real receipt looks like.
 */
export function ReceiptTestSheet() {
  return <section className="print-only invoice-sheet" dir="rtl" aria-label="إيصال تجريبي" data-testid="receipt-test-sheet">
    <ReceiptHead />
    <ReceiptId number="TEST-0001" badges={['تجريبي']} />
    <div className="invoice-block invoice-meta">
      <ReceiptRow k="التاريخ" v="01/12/2026, 09:30 PM" />
      <ReceiptRow k="الكاشير" v="كاشير تجريبي" />
      <ReceiptRow k="الدفع" v="نقدًا" />
    </div>
    <ReceiptBlock title="وقت اللعب">
      <div className="invoice-seg">
        <ReceiptRow k="الجهاز" v="PS5 - 1" strong />
        <ReceiptRow k="بداية الوقت" v="08:00 PM" />
        <ReceiptRow k="نهاية الوقت" v="09:30 PM" />
        <ReceiptRow k="المدة (دقيقة:ثانية)" v="01:30" />
        <ReceiptRow k="نوع اللعب" v="متعدد" />
        <ReceiptRow k="سعر الساعة" v="40.00 ج.م" />
      </div>
      <ReceiptRow k="إجمالي اللعب" v="60.00 ج.م" strong />
    </ReceiptBlock>
    <ReceiptBlock title="المشروبات والمنتجات">
      <table className="invoice-table">
        <thead><tr><th scope="col">الصنف</th><th scope="col">العدد</th><th scope="col">السعر</th><th scope="col">الإجمالي</th></tr></thead>
        <tbody>
          <tr><td>بيبسي</td><td>2</td><td>20.00</td><td>40.00</td></tr>
          <tr><td>شيبسي</td><td>1</td><td>10.00</td><td>10.00</td></tr>
          <tr><td>مياه</td><td>1</td><td>5.00</td><td>5.00</td></tr>
        </tbody>
      </table>
      <ReceiptRow k="إجمالي المنتجات" v="55.00 ج.م" strong />
    </ReceiptBlock>
    {RECEIPT_CHEER && <p className="invoice-cheer">{RECEIPT_CHEER}</p>}
    <ReceiptDue amount="115.00 ج.م" />
    <ReceiptFoot />
  </section>
}
