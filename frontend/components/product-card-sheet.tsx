'use client'

import { useEffect, useState } from 'react'
import { ChefHat, X } from 'lucide-react'
import { StaffDialog } from '@/components/staff-dialog'
import { getProductCard, type ApiProduct, type ApiProductCard } from '@/lib/ghost-api'
import { formatMoney as money } from '@/lib/money'
import { prepCard } from '@/lib/prep-steps'

/**
 * The staff card for one product: what goes into a serving and how it is made.
 *
 * It exists so a cashier can answer "what is in this?" without asking the kitchen, and without ever seeing a cost or a
 * margin: the server only sends name, unit and quantity per ingredient. Nothing here can be edited or sold.
 */
export function ProductCardSheet({ token, product, onClose, extras = [], onAddExtra }: { token: string; product: ApiProduct; onClose: () => void; extras?: ApiProduct[]; onAddExtra?: (extra: ApiProduct) => void }) {
  const [card, setCard] = useState<ApiProductCard | null>(null)
  const [cups, setCups] = useState(1)
  const [error, setError] = useState('')
  useEffect(() => {
    let live = true
    getProductCard(token, product.id).then((value) => { if (live) setCard(value) }).catch(() => { if (live) setError('تعذر تحميل بطاقة الصنف. جرّب مرة أخرى.') })
    return () => { live = false }
  }, [token, product.id])

  // Read-only multiplier: it only scales what is shown, it never changes stock, cost or the invoice.
  const quantity = (value: number) => new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(value * cups)
  const prep = prepCard(card?.prepSteps)
  return <StaffDialog label={`بطاقة ${product.name}`} onClose={onClose} className="product-card-sheet">
    <div className="panel-heading"><div><h2>{product.name}</h2><p className="ov-empty">{product.category || 'بدون تصنيف'} · {product.status === 'PendingPricing' ? 'بانتظار التسعير' : money(product.salePrice)}</p></div><button type="button" aria-label="إغلاق" className="pos-del" onClick={onClose}><X size={16} /></button></div>
    {error && <p role="alert" className="admin-login-error">{error}</p>}
    {!card && !error && <p aria-live="polite">جاري تحميل البطاقة…</p>}
    {card && <>
      {card.ingredients.length > 0 && <div className="invoice-row" data-testid="product-card-cups" style={{ alignItems: 'center', gap: 8 }}>
        <span>عدد الأكواب</span>
        <button type="button" aria-label="أقل" className="pos-del" disabled={cups <= 1} onClick={() => setCups((c) => Math.max(1, c - 1))}>−</button>
        <strong className="admin-mono">{cups}</strong>
        <button type="button" aria-label="أكثر" className="pos-del" disabled={cups >= 10} onClick={() => setCups((c) => Math.min(10, c + 1))}>+</button>
        <span className="ov-empty">{cups === 1 ? 'مقادير كوب واحد' : `مقادير ${cups} أكواب مجمّعة`}</span>
      </div>}
      {card.ingredients.length > 0
        ? <div className="admin-table-scroll product-card-table"><table className="admin-data-table" data-testid="product-card-ingredients"><thead><tr><th scope="col">المكوّن</th><th scope="col">الكمية</th><th scope="col">الوحدة</th></tr></thead>
          <tbody>{card.ingredients.map((i, n) => <tr key={n}><td>{i.name}</td><td>{quantity(i.quantity)}</td><td>{i.unit}</td></tr>)}</tbody></table></div>
        : <p className="ov-empty">لا توجد مكوّنات مسجلة لهذا الصنف.</p>}
      {prep.steps.length > 0 && <div className="product-card-prep" data-testid="product-card-prep">
        <h3><ChefHat size={15} /> طريقة التحضير</h3>
        {prep.ingredients.length > 0 && <section className="prep-section" data-testid="prep-ingredients">
          <h4>المقادير</h4>
          <ul className="prep-ingredient-grid">
            {prep.ingredients.map((i, n) => <li key={n}>{i.qty && <b className="admin-mono">{i.qty}</b>}<span>{i.name}</span></li>)}
          </ul>
        </section>}
        {prep.serving.length > 0 && <section className="prep-section" data-testid="prep-serving">
          <h4>التقديم</h4>
          <ul className="prep-serving-list">{prep.serving.map((s, n) => <li key={n}>{s}</li>)}</ul>
        </section>}
        <section className="prep-section">
          <h4>الخطوات</h4>
          <ol className="prep-steps" data-testid="prep-steps">{prep.steps.map((step, i) => <li key={i}><span>{step}</span></li>)}</ol>
        </section>
      </div>}
    </>}
    {extras.length > 0 && <div className="product-card-extras" data-testid="product-card-extras">
      <h3>إضافات مع الكوب</h3>
      <p className="ov-empty">كل إضافة بتبقى سطر لوحدها على نفس الفاتورة، وخاماتها بتنقص من المخزون.</p>
      {extras.map((extra) => <div key={extra.id} className="invoice-row">
        <strong>{extra.name}</strong><span className="admin-mono">{money(extra.salePrice)}</span>
        <button type="button" className="secondary-button" disabled={!onAddExtra} data-testid={`add-extra-${extra.id}`} onClick={() => onAddExtra?.(extra)}>أضف للسلة</button>
      </div>)}
    </div>}
    <button type="button" className="primary-button" onClick={onClose}>تم</button>
  </StaffDialog>
}
