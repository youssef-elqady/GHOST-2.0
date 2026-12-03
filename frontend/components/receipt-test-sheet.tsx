'use client'

import { GhostMarkReceipt } from '@/components/ghost-mark-receipt'
import { RECEIPT_CHEER } from '@/lib/receipt-copy'

/**
 * The slip the shop prints from Admin -> Settings to pick a print profile.
 *
 * It is a sample, not a sale: the numbers are fixed and nothing is sent to the server, so trying profiles on the real
 * printer never touches money or stock. It uses the same markup and classes as the real invoice, so what the owner sees
 * on paper is what a real receipt looks like.
 */
export function ReceiptTestSheet() {
  return <section className="print-only invoice-sheet" dir="rtl" aria-label="إيصال تجريبي" data-testid="receipt-test-sheet">
    <header className="invoice-head">
      <span className="invoice-mark" aria-hidden="true"><GhostMarkReceipt size={38} /></span>
      <strong>GHOST</strong>
      <span className="invoice-ar">جوست</span>
    </header>
    <div className="invoice-id"><span>فاتورة <b dir="ltr">TEST-0001</b></span><em>تجريبي</em></div>
    <div className="invoice-block">
      <div className="invoice-row"><span>التاريخ</span><b dir="ltr">01/12/2026, 09:30 PM</b></div>
      <div className="invoice-row"><span>الكاشير</span><b>كاشير تجريبي</b></div>
      <div className="invoice-row"><span>الدفع</span><b>نقدًا</b></div>
    </div>
    <div className="invoice-block">
      <h3>وقت اللعب</h3>
      <div className="invoice-seg">
        <div className="invoice-row strong"><span>الجهاز</span><b>PS5 - 1</b></div>
        <div className="invoice-row"><span>بداية الوقت</span><b dir="ltr">08:00 PM</b></div>
        <div className="invoice-row"><span>نهاية الوقت</span><b dir="ltr">09:30 PM</b></div>
        <div className="invoice-row"><span>المدة (دقيقة:ثانية)</span><b dir="ltr">01:30</b></div>
        <div className="invoice-row"><span>نوع اللعب</span><b>متعدد</b></div>
        <div className="invoice-row"><span>سعر الساعة</span><b dir="ltr">40.00 ج.م</b></div>
      </div>
      <div className="invoice-row strong"><span>إجمالي اللعب</span><b dir="ltr">60.00 ج.م</b></div>
    </div>
    <div className="invoice-block">
      <h3>المشروبات والمنتجات</h3>
      <table className="invoice-table">
        <thead><tr><th scope="col">الصنف</th><th scope="col">العدد</th><th scope="col">السعر</th><th scope="col">الإجمالي</th></tr></thead>
        <tbody>
          <tr><td>بيبسي</td><td>2</td><td dir="ltr">20.00</td><td dir="ltr">40.00</td></tr>
          <tr><td>شيبسي</td><td>1</td><td dir="ltr">10.00</td><td dir="ltr">10.00</td></tr>
          <tr><td>مياه</td><td>1</td><td dir="ltr">5.00</td><td dir="ltr">5.00</td></tr>
        </tbody>
      </table>
      <div className="invoice-row strong"><span>إجمالي المنتجات</span><b dir="ltr">55.00 ج.م</b></div>
    </div>
    {RECEIPT_CHEER && <p className="invoice-cheer">{RECEIPT_CHEER}</p>}
    <div className="invoice-due"><span>المطلوب</span><b dir="ltr">115.00 ج.م</b></div>
    <footer className="invoice-foot"><strong>شكرًا لاختياركم GHOST</strong><span>نسعد بخدمتكم دائمًا</span></footer>
  </section>
}
