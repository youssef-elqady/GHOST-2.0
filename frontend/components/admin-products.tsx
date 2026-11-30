'use client'

import { stockMovementLabel } from '@/lib/labels'
import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { SectionIcon } from '@/components/product-thumb'
import { SectionTabs, type SectionFilter } from '@/components/section-tabs'
import { ALL_CATEGORIES, sectionLabel, sectionOf } from '@/lib/categories'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { approveReceipt, createProduct, getCurrentShift, getProductMovements, listAllProducts, listStockReceipts, rejectReceipt, setProductEnabled, setProductPrice, setProductStaffPrice, type ApiProduct, type ApiReceipt, type ApiStockMovement, type ReceiptRejectionOutcomeName } from '@/lib/ghost-api'
import { useConfirm } from '@/components/confirm-dialog'

type Props = { token: string; digits: DigitMode; timezone: string }
const productStatus = (s: string) => s === 'Active' ? 'نشط' : s === 'PendingPricing' ? 'بانتظار التسعير' : s === 'Disabled' ? 'معطل' : s
const receiptStatus = (s: string) => s === 'Pending' ? 'بانتظار المراجعة' : s === 'Approved' ? 'معتمد' : s === 'Rejected' ? 'مرفوض' : s

/** Catalog from GET /api/products. Admin can set a price (with a reason), enable or disable, and read stock movements. */
export function AdminProducts({ token, digits, timezone }: Props) {
  const confirm = useConfirm()
  const [revision, setRevision] = useState(0)
  const [search, setSearch] = useState('')
  const state = useLoad<ApiProduct[]>(() => listAllProducts(token, search.trim() || undefined), [token, revision, search])
  const [staffPriceFor, setStaffPriceFor] = useState<string | null>(null)
  const [staffPrice, setStaffPrice] = useState('')
  const [priceFor, setPriceFor] = useState<string | null>(null)
  const [price, setPrice] = useState('')
  const [reason, setReason] = useState('')
  const [moves, setMoves] = useState<{ id: string; rows: ApiStockMovement[] } | null>(null)
  const [sectionFilter, setSectionFilter] = useState<SectionFilter>('all')
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [np, setNp] = useState({ name: '', barcode: '', category: 'مشروبات غازية', unit: 'قطعة', price: '', minStock: '0' })

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true); setError(''); setMessage('')
    try { await action(); setMessage(done); setRevision((r) => r + 1); return true }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تنفيذ العملية.'); return false }
    finally { setBusy(false) }
  }
  const validNew = np.name.trim() !== '' && np.category.trim() !== '' && np.unit.trim() !== '' && np.price.trim() !== '' && Number(np.price) >= 0 && Number(np.minStock) >= 0
  async function addProduct(e: React.FormEvent) {
    e.preventDefault()
    if (!validNew) return
    if (await run(() => createProduct(token, { name: np.name.trim(), barcode: np.barcode.trim() || undefined, category: np.category.trim(), unit: np.unit.trim(), salePrice: Number(np.price), minStock: Number(np.minStock), trackStock: true }), 'تمت إضافة المنتج.')) setNp({ ...np, name: '', barcode: '', price: '' })
  }
  const items = state.data ?? []
  return <div className="admin-page-content">
    <PageHeader title="المنتجات" description="كتالوج المنتجات والمخزون الحالي. تغيير السعر يُسجَّل في التدقيق مع السبب." />
    <form aria-label="إضافة منتج" onSubmit={(e) => void addProduct(e)}>
      <h2>إضافة منتج</h2>
      <label>الاسم <input required maxLength={150} value={np.name} onChange={(e) => setNp({ ...np, name: e.target.value })} /><small data-testid="name-counter">{np.name.length} / 150</small>{np.name.trim() !== '' && /^[0-9٠-٩\s.,-]+$/.test(np.name) && <small role="alert" style={{ color: '#b42318' }}>الاسم أرقام فقط. تأكد أنه اسم المنتج.</small>}</label>
      <label>الباركود (اختياري) <input dir="ltr" maxLength={64} value={np.barcode} onChange={(e) => setNp({ ...np, barcode: e.target.value })} /></label>
      <label>الفئة <select required value={np.category} onChange={(e) => setNp({ ...np, category: e.target.value })}>{ALL_CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}</select></label>
      <label>وحدة البيع <select required value={np.unit} onChange={(e) => setNp({ ...np, unit: e.target.value })}>{['قطعة', 'زجاجة', 'علبة', 'كوب', 'كيس', 'كرتونة'].map((u) => <option key={u} value={u}>{u}</option>)}</select><small>تُقاس بها الكمية، مثل قطعة أو زجاجة. عدد الوحدات يُسجَّل عند التوريد.</small></label>
      <label>سعر البيع (ج.م) <input required inputMode="decimal" dir="ltr" value={np.price} onChange={(e) => setNp({ ...np, price: e.target.value })} />{np.price.trim() !== '' && !(Number(np.price) >= 0) && <small role="alert" style={{ color: '#b42318' }}>اكتب سعرًا صحيحًا بالأرقام.</small>}</label>
      <label>حد التنبيه للمخزون <input inputMode="decimal" dir="ltr" value={np.minStock} onChange={(e) => setNp({ ...np, minStock: e.target.value })} />{!(Number(np.minStock) >= 0) && <small role="alert" style={{ color: '#b42318' }}>اكتب عددًا صحيحًا لا يقل عن صفر.</small>}</label>
      <button type="submit" disabled={busy || !validNew}>إضافة</button>
    </form>
    <label>بحث <input value={search} onChange={(e) => setSearch(e.target.value)} aria-label="بحث عن منتج" /></label>
    {message && <p role="status">{message}</p>}
    {error && <p role="alert" className="admin-login-error">{error}</p>}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <p>لا توجد منتجات.</p>}
    {items.length > 0 && <SectionTabs products={items} value={sectionFilter} onChange={setSectionFilter} />}
    {items.length > 0 && <div className="admin-table-scroll"><table className="admin-data-table">
      <thead><tr><th scope="col">المنتج</th><th scope="col">الباركود</th><th scope="col">الفئة</th><th scope="col">سعر البيع</th><th scope="col">تكلفة الشراء</th><th scope="col">ربح القطعة</th><th scope="col">الهامش</th><th scope="col">ستاف</th><th scope="col">المخزون</th><th scope="col">الحالة</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
      <tbody>{items.filter((p) => sectionFilter === 'all' || sectionOf(p.category, p.name) === sectionFilter).map((p) => <tr key={p.id}>
                <td><span className="cell-with-thumb"><SectionIcon id={sectionOf(p.category, p.name)} size={16} />{p.name}</span></td><td className="admin-mono">{p.barcode ?? '—'}</td><td>{p.category}<small className="cell-sub">{sectionLabel(sectionOf(p.category, p.name))}</small></td><td className="admin-mono">{formatCurrency(p.salePrice, digits)}</td>
        <td className="admin-mono" data-testid="product-cost">{p.avgCost > 0 ? formatCurrency(p.avgCost, digits) : 'بدون تكلفة'}</td>
        <td className="admin-mono" data-testid="product-profit" style={p.avgCost > 0 && p.salePrice > 0 && p.salePrice < p.avgCost ? { color: '#b44b4b', fontWeight: 600 } : undefined}>{p.avgCost > 0 && p.salePrice > 0 ? formatCurrency(p.salePrice - p.avgCost, digits) : '—'}</td>
        <td className="admin-mono" data-testid="product-margin" style={p.avgCost > 0 && p.salePrice < p.avgCost ? { color: '#b44b4b', fontWeight: 600 } : undefined}>{p.avgCost > 0 && p.salePrice > 0 ? `${formatDigits(String(Math.round(((p.salePrice - p.avgCost) / p.salePrice) * 10000) / 100), digits)}%` : '—'}</td>
        <td className="admin-mono" data-testid="product-staff-price" style={p.staffPrice != null && p.avgCost > 0 && p.staffPrice < p.avgCost ? { color: '#b44b4b', fontWeight: 600 } : undefined}>{p.staffPrice != null ? formatCurrency(p.staffPrice, digits) : '—'}</td>
        <td>{p.trackStock ? formatDigits(String(p.stockQuantity), digits) : 'غير متتبع'}</td><td>{productStatus(p.status)}</td>
        <td className="product-actions-cell">
          <button type="button" onClick={() => { setPriceFor(priceFor === p.id ? null : p.id); setPrice(String(p.salePrice)); setReason('') }}>السعر</button>{' '}
          <button type="button" onClick={() => { setStaffPriceFor(staffPriceFor === p.id ? null : p.id); setStaffPrice(p.staffPrice != null ? String(p.staffPrice) : '') }}>الستاف</button>{' '}
          <button type="button" disabled={busy} onClick={async () => { if (await confirm({ title: p.status === 'Disabled' ? 'تفعيل منتج' : 'تعطيل منتج', danger: p.status !== 'Disabled', confirmLabel: p.status === 'Disabled' ? 'تفعيل' : 'تعطيل', message: p.status === 'Disabled' ? 'تفعيل هذا المنتج؟' : 'تعطيل هذا المنتج؟ لن يمكن بيعه.' })) void run(() => setProductEnabled(token, p.id, p.status === 'Disabled'), p.status === 'Disabled' ? 'تم تفعيل المنتج.' : 'تم تعطيل المنتج.') }}>{p.status === 'Disabled' ? 'تفعيل' : 'تعطيل'}</button>{' '}
          <button type="button" onClick={() => { getProductMovements(token, p.id).then((rows) => setMoves({ id: p.id, rows }), (e) => setError(e instanceof Error ? e.message : 'تعذر تحميل الحركات.')) }}>حركات</button>
          {staffPriceFor === p.id && <div>
            <label>سعر الستاف <input inputMode="decimal" value={staffPrice} onChange={(e) => setStaffPrice(e.target.value)} aria-label={`سعر الستاف ${p.name}`} placeholder="فاضي يعني سعر البيع" /></label>{' '}
            <button type="button" disabled={busy || (staffPrice.trim() !== '' && !(Number(staffPrice) >= 0))} onClick={() => void run(() => setProductStaffPrice(token, p.id, staffPrice.trim() === '' ? null : Number(staffPrice)), 'تم حفظ سعر الستاف.').then((ok) => { if (ok) setStaffPriceFor(null) })}>حفظ</button>
          </div>}
          {priceFor === p.id && <div>
            <label>السعر الجديد <input inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} aria-label={`سعر ${p.name}`} /></label>{' '}
            <label>السبب <input value={reason} onChange={(e) => setReason(e.target.value)} aria-label={`سبب تغيير سعر ${p.name}`} /></label>{' '}
            <button type="button" disabled={busy || !reason.trim() || !(Number(price) >= 0) || price.trim() === ''} onClick={async () => { if (await confirm({ title: 'تغيير السعر', message: `تغيير سعر ${p.name} إلى ${price}؟`, confirmLabel: 'حفظ السعر' })) void run(() => setProductPrice(token, p.id, Number(price), reason.trim()), 'تم حفظ السعر.').then((ok) => { if (ok) setPriceFor(null) }) }}>حفظ</button>
          </div>}
        </td>
      </tr>)}</tbody>
    </table></div>}
    {moves && <div><h2>حركات المخزون</h2>{moves.rows.length === 0 ? <p>لا توجد حركات.</p> : <div className="admin-table-scroll"><table className="admin-data-table">
      <thead><tr><th scope="col">الوقت</th><th scope="col">النوع</th><th scope="col">التغير</th><th scope="col">الرصيد بعد</th><th scope="col">السبب</th></tr></thead>
      <tbody>{moves.rows.map((m) => <tr key={m.id}><td>{when(m.createdAt, timezone)}</td><td>{stockMovementLabel(m.type)}{(m.correctedQuantity ?? 0) > 0 && <small className="subheading" style={{ display: 'block' }}>تم التصحيح · خُصم {formatDigits(String(m.correctedQuantity), digits)} من الكمية الأصلية</small>}</td><td>{formatDigits(String(m.qtyDelta), digits)}</td><td>{formatDigits(String(m.balanceAfter), digits)}</td><td>{m.reason}</td></tr>)}</tbody>
    </table></div>}</div>}
  </div>
}

/** Stock receipts review. Approve, or reject with an explicit money outcome the Admin must choose (ReverseCash is preselected). */
export function AdminInventory({ token, digits, timezone }: Props) {
  const confirm = useConfirm()
  const [revision, setRevision] = useState(0)
  const state = useLoad<{ receipts: ApiReceipt[]; products: ApiProduct[] }>(async () => {
    const [receipts, products] = await Promise.all([listStockReceipts(token), listAllProducts(token)])
    return { receipts, products }
  }, [token, revision])
  const [rejectFor, setRejectFor] = useState<string | null>(null)
  const [reason, setReason] = useState('')
  const [outcome, setOutcome] = useState<ReceiptRejectionOutcomeName | ''>('ReverseCash')
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const names = new Map((state.data?.products ?? []).map((p) => [p.id, p.name]))

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true); setError(''); setMessage('')
    try { await action(); setMessage(done); setRevision((r) => r + 1); return true }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تنفيذ العملية.'); return false }
    finally { setBusy(false) }
  }
  async function reject(r: ApiReceipt) {
    if (!outcome || !reason.trim()) return
    let cashReturnShiftId: string | undefined
    if (outcome === 'ReverseCash') {
      const shift = await getCurrentShift(token).catch(() => null)
      if (!shift) { setError('إرجاع النقدية يتطلب شيفتًا مفتوحًا حاليًا.'); return }
      cashReturnShiftId = shift.id
    }
    const label = outcome === 'ReverseCash' ? 'تعود النقدية إلى الخزينة المفتوحة' : 'لا تعود نقدية ويُحمَّل العجز على الموظف'
    if (!(await confirm({ title: 'رفض الاستلام', danger: true, confirmLabel: 'رفض الاستلام', message: `رفض الاستلام. ${label}. متابعة؟` }))) return
    if (await run(() => rejectReceipt(token, r.id, { reason: reason.trim(), outcome, cashReturnShiftId }), 'تم رفض الاستلام.')) { setRejectFor(null); setReason(''); setOutcome('ReverseCash') }
  }
  const receipts = state.data?.receipts ?? []
  return <div className="admin-page-content">
    <PageHeader title="المخزون" description="مراجعة استلامات البضاعة. الموافقة والرفض عمليات مسجلة في التدقيق." />
    {message && <p role="status">{message}</p>}
    {error && <p role="alert" className="admin-login-error">{error}</p>}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && receipts.length === 0 && <p>لا توجد استلامات.</p>}
    {receipts.map((r) => <section key={r.id} aria-label={`استلام ${r.invoiceReference ?? r.id}`}>
      <h2>{r.supplierName ?? 'مورد غير مسجل'}{r.invoiceReference ? ` · ${r.invoiceReference}` : ''}</h2>
      <p>{receiptStatus(r.status)} · {when(r.createdAt, timezone)} · الإجمالي {formatCurrency(r.totalCost, digits)}{r.rejectionReason ? ` · سبب الرفض: ${r.rejectionReason}` : ''}</p>
      <ul>{r.items.map((it, i) => <li key={i}>{names.get(it.productId) ?? 'منتج'} × {formatDigits(String(it.quantity), digits)} بسعر {formatCurrency(it.unitCost, digits)}</li>)}</ul>
      {r.status === 'Pending' && <>
        <button type="button" disabled={busy} onClick={async () => { if (await confirm({ title: 'اعتماد الاستلام', message: 'اعتماد هذا الاستلام؟', confirmLabel: 'اعتماد' })) void run(() => approveReceipt(token, r.id), 'تم اعتماد الاستلام.') }}>اعتماد</button>{' '}
        <button type="button" disabled={busy} onClick={() => { setRejectFor(rejectFor === r.id ? null : r.id); setReason(''); setOutcome('ReverseCash') }}>رفض</button>
        {rejectFor === r.id && <div>
          <label>سبب الرفض <input value={reason} onChange={(e) => setReason(e.target.value)} aria-label="سبب الرفض" /></label>
          <fieldset><legend>مصير المبلغ (الافتراضي: تعود للدرج)</legend>
            <label><input type="radio" name={`o-${r.id}`} checked={outcome === 'ReverseCash'} onChange={() => setOutcome('ReverseCash')} /> تعود النقدية إلى الخزينة المفتوحة حاليًا</label>{' '}
            <label><input type="radio" name={`o-${r.id}`} checked={outcome === 'ChargeToStaff'} onChange={() => setOutcome('ChargeToStaff')} /> لا تعود نقدية ويُسجَّل العجز باسم الموظف في سجل المراجعة (لا يُخصم من مرتبه تلقائيًا)</label>
          </fieldset>
          <button type="button" disabled={busy || !outcome || !reason.trim()} onClick={() => void reject(r)}>تأكيد الرفض</button>
        </div>}
      </>}
    </section>)}
  </div>
}
