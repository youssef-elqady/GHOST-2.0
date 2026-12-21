'use client'

import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { stockMovementLabel } from '@/lib/labels'
import { useEffect, useState } from 'react'
import { Drawer, DrawerMore } from '@/components/drawer'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { PageHeader } from '@/components/ui/page-header'
import { SectionTabs, type SectionFilter } from '@/components/section-tabs'
import { Search } from 'lucide-react'
import styles from '@/components/admin-row-list.module.css'
import inv from '@/components/admin-inventory.module.css'
import { ALL_CATEGORIES, sectionOf } from '@/lib/categories'
import { getRecipe, type Recipe } from '@/lib/api-v2'
import { getCategories, type ApiCategory, renameProduct } from '@/lib/api-v2'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { foldName } from '@/lib/customer-search'
import { createProduct, deleteProduct, getCurrentShift, getProductMovements, listAllProducts, listUsers, listStockReceipts, rejectReceipt, setProductEnabled, setProductPrice, setProductStaffPrice, setProductTrackStock, setProductStockThreshold, type ApiProduct, type ApiReceipt, type ApiStockMovement, type ReceiptRejectionOutcomeName, setProductPack } from '@/lib/ghost-api'
import { useConfirm } from '@/components/confirm-dialog'
import { categoryToAdopt, recipeForSelection } from '@/lib/products-panel'

type Props = { token: string; digits: DigitMode; timezone: string }
const productStatus = (s: string) => s === 'Active' ? 'نشط' : s === 'PendingPricing' ? 'بانتظار التسعير' : s === 'Disabled' ? 'معطل' : s
const receiptStatus = (s: string) => s === 'Pending' ? 'بانتظار المراجعة' : s === 'Approved' ? 'معتمد' : s === 'Rejected' ? 'مرفوض' : s

/** Catalog from GET /api/products. Admin can set a price (with a reason), enable or disable, and read stock movements. */
export function AdminProducts({ token, digits, timezone }: Props) {
  const confirm = useConfirm()
  const [revision, setRevision] = useState(0)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [adding, setAdding] = useState(false)
  const [search, setSearch] = useState('')
  const state = useLoad<ApiProduct[]>(() => listAllProducts(token, search.trim() || undefined), [token, revision, search])
  const [staffPriceFor, setStaffPriceFor] = useState<string | null>(null)
  const [staffPrice, setStaffPrice] = useState('')
  const [packFor, setPackFor] = useState<string | null>(null)
  const [packName, setPackName] = useState('')
  const [packSize, setPackSize] = useState('')
  const [priceFor, setPriceFor] = useState<string | null>(null)
  const [nameFor, setNameFor] = useState<string | null>(null)
  const [newName, setNewName] = useState('')
  const [price, setPrice] = useState('')
  const [reason, setReason] = useState('')
  const [moves, setMoves] = useState<{ id: string; rows: ApiStockMovement[] } | null>(null)
  const [thresholdFor, setThresholdFor] = useState<string | null>(null); const [threshold, setThreshold] = useState('10')
  const [recipe, setRecipe] = useState<{ id: string; data: Recipe } | null>(null)
  // One fetch per opened product, and only for a drink: his 3 Dec 22:46(b).
  const openProduct = state.data?.find((p) => p.id === selectedId) ?? null
  const openIsDrink = openProduct ? !openProduct.isIngredient : false
  useEffect(() => {
    // A recipe is fetched for the drink in front of the admin and for nothing else. The panel shows a recipe only for the
    // product it was fetched for (recipeForSelection), so there is nothing to clear here when the selection changes, and
    // no state is set on this path at all (21 Dec 2026).
    if (!selectedId || !openIsDrink) return
    let live = true
    getRecipe(token, selectedId).then(
      (data) => { if (live) setRecipe({ id: selectedId, data }) },
      () => { if (live) setRecipe({ id: selectedId, data: { productId: selectedId, lines: [], totalCost: 0, recipeStatus: 'None', recipeApprovedAtUtc: null } }) })
    return () => { live = false }
  }, [token, selectedId, openIsDrink])
  const [sectionFilter, setSectionFilter] = useState<SectionFilter>('all')
  const toast = useToast()
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [busy, setBusy] = useState(false)
  const [np, setNp] = useState({ name: '', barcode: '', category: 'مشروبات غازية', unit: 'قطعة', price: '', minStock: '10' })

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await action(); toast.success(done); setRevision((r) => r + 1); return true }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تنفيذ العملية.'); setErrorDetails(rawErrorDetails(e)); return false }
    finally { setBusy(false) }
  }
  const validNew = np.name.trim() !== '' && np.category.trim() !== '' && np.unit.trim() !== '' && np.price.trim() !== '' && Number(np.price) >= 0 && Number(np.minStock) >= 0
  async function addProduct(e: React.FormEvent) {
    e.preventDefault()
    if (!validNew) return
    // Same rule the server enforces: a name the venue already has is refused before the call. The list here may be
    // narrowed by the search box, so this is a shortcut for the Admin, never the guarantee - the server refuses it too.
    const duplicate = (state.data ?? []).find((p) => foldName(p.name) === foldName(np.name))
    if (duplicate) { setError(`الاسم ده موجود بالفعل: ${duplicate.name}. اختَرْه من القائمة بدل ما تضيفه تاني.`); setErrorDetails(undefined); return }
    if (await run(() => createProduct(token, { name: np.name.trim(), barcode: np.barcode.trim() || undefined, category: np.category.trim(), unit: np.unit.trim(), salePrice: Number(np.price), minStock: Number(np.minStock), trackStock: true }), 'تمت إضافة المنتج.')) setNp({ ...np, name: '', barcode: '', price: '' })
  }
  const users = useLoad<Record<string, string>>(async () => { try { const r = await listUsers(token, { pageSize: 200 }); return Object.fromEntries(r.items.map((u) => [u.id, u.fullName || u.userName])) } catch { return {} } }, [token])
  // The real category list from the catalog page, so a category the admin adds shows up here at once.
  const cats = useLoad<ApiCategory[]>(async () => { try { return await getCategories(token) } catch { return [] } }, [token])
  const categoryOptions = (cats.data ?? []).filter((c) => !c.isHidden).map((c) => c.name)
  const categories = categoryOptions.length > 0 ? categoryOptions : ALL_CATEGORIES
  useEffect(() => {
    // The default category comes from the server's own list (lib/products-panel.ts). Adopting it here, once per change of
    // that list, keeps it from rewriting what the admin typed on every keystroke elsewhere.
    const adopt = categoryToAdopt(np.category, categoryOptions)
    // eslint-disable-next-line react-hooks/set-state-in-effect
    if (adopt) setNp((current) => ({ ...current, category: adopt }))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [categoryOptions.join('|')])
  const items = state.data ?? []
  const selected = items.find((p) => p.id === selectedId)
  return <div className="admin-page-content">
    <PageHeader title="المنتجات" description="كتالوج المنتجات والمخزون الحالي. تغيير السعر يُسجَّل في التدقيق مع السبب." />
    <Button onClick={() => setAdding(!adding)}>{adding ? 'إغلاق الإضافة' : 'إضافة منتج'}</Button>
    {adding && <form aria-label="إضافة منتج" onSubmit={(e) => void addProduct(e)}>
      <h2>إضافة منتج</h2>
      <label>الاسم <input required maxLength={150} value={np.name} onChange={(e) => setNp({ ...np, name: e.target.value })} /><small data-testid="name-counter">{np.name.length} / 150</small>{np.name.trim() !== '' && /^[0-9٠-٩\s.,-]+$/.test(np.name) && <small role="alert" className="calm-danger">الاسم أرقام فقط. تأكد أنه اسم المنتج.</small>}</label>
      <label>الباركود (اختياري) <input dir="ltr" maxLength={64} value={np.barcode} onChange={(e) => setNp({ ...np, barcode: e.target.value })} /></label>
      <label>الفئة <select required value={np.category} onChange={(e) => setNp({ ...np, category: e.target.value })}>{categories.map((c) => <option key={c} value={c}>{c}</option>)}</select></label>
      <label>وحدة البيع <select required value={np.unit} onChange={(e) => setNp({ ...np, unit: e.target.value })}>{['قطعة', 'زجاجة', 'علبة', 'كوب', 'كيس', 'كرتونة'].map((u) => <option key={u} value={u}>{u}</option>)}</select><small>تُقاس بها الكمية، مثل قطعة أو زجاجة. عدد الوحدات يُسجَّل عند التوريد.</small></label>
      <label>سعر البيع (ج.م) <input required inputMode="decimal" dir="ltr" value={np.price} onChange={(e) => setNp({ ...np, price: e.target.value })} />{np.price.trim() !== '' && !(Number(np.price) >= 0) && <small role="alert" className="calm-danger">اكتب سعرًا صحيحًا بالأرقام.</small>}</label>
      <label>حد التنبيه للمخزون <input inputMode="decimal" dir="ltr" value={np.minStock} onChange={(e) => setNp({ ...np, minStock: e.target.value })} />{!(Number(np.minStock) >= 0) && <small role="alert" className="calm-danger">اكتب عددًا صحيحًا لا يقل عن صفر.</small>}</label>
      <button type="submit" disabled={busy || !validNew}>إضافة</button>
    </form>}
    <label>بحث <input value={search} onChange={(e) => setSearch(e.target.value)} aria-label="بحث عن منتج" /></label>
        {!selected && error && <p role="alert" className="admin-login-error">{error}</p>}{!selected && error && <ErrorDetails text={errorDetails} />}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <Empty title="لا توجد منتجات" description="غيّر البحث أو أضف منتجًا جديدًا." />}
    {items.length > 0 && <SectionTabs products={items} value={sectionFilter} onChange={setSectionFilter} />}
    <div className="calm-device-list">{items.filter((p) => sectionFilter === 'all' || sectionOf(p.category, p.name) === sectionFilter).map((p) => <article key={p.id} className="calm-device-row">
      <strong>{p.name}</strong><Badge tone={p.status === 'Disabled' ? 'danger' : p.status !== 'Active' ? 'warning' : 'success'}>{productStatus(p.status)}</Badge>
      {p.trackStock && p.stockQuantity < p.minStock && <Badge tone="danger" data-testid="low-stock-badge">قليل في المخزون</Badge>}
      {/* Owner's rule 1 (6 Dec 2026): a product with no price is never shown as 0 ج.م. A raw material has no price at all. */}
      <span className="calm-device-rate">{p.isIngredient ? '—' : p.status === 'PendingPricing' ? 'بانتظار التسعير' : formatCurrency(p.salePrice, digits)}</span><Button variant="secondary" size="sm" onClick={() => { setSelectedId(p.id); setPriceFor(null); setStaffPriceFor(null); setMoves(null) }}>تفاصيل</Button>
    </article>)}</div>
    {selected && <Drawer title={selected.name} onClose={() => { setSelectedId(null); setPriceFor(null); setStaffPriceFor(null); setMoves(null) }}>
      {error && <p role="alert" className="calm-danger">{error}</p>}{error && <ErrorDetails text={errorDetails} />}
      {!selected.isIngredient && <section data-testid="product-recipe" style={{ marginTop: 16 }}>
        <h3>مكوناته وتكلفته</h3>
        {(() => {
          // His 3 Dec 22:46(b): opening any drink shows what is in it, how much of each, and what the drink costs.
          const shown = recipeForSelection(recipe, selected.id)
          if (!shown) return <p className="subheading">جارٍ تحميل المكونات…</p>
          if (shown.lines.length === 0) return <p className="subheading">المشروب ده مالهوش وصفة. ضيف مكوناته من «الأقسام والخامات» ← «مكونات المشروبات».</p>
          return <>
            <div className="admin-table-scroll"><table className="admin-data-table"><thead><tr><th scope="col">المكوّن</th><th scope="col">الكمية في الكوب</th><th scope="col">تكلفته</th></tr></thead>
              <tbody>{shown.lines.map((l) => <tr key={l.ingredientId}><td>{l.ingredientName}</td><td>{`${formatDigits(String(Math.round(l.quantity * 1000) / 1000), digits)} ${l.unit}`}</td><td className="admin-mono">{formatCurrency(l.lineCost, digits)}</td></tr>)}</tbody></table></div>
            <p data-testid="product-recipe-cost"><strong>تكلفة المشروب: {formatCurrency(shown.totalCost, digits)}</strong></p>
          </>
        })()}
      </section>}
      <dl className="calm-detail-list"><div><dt>الحالة</dt><dd>{productStatus(selected.status)}</dd></div><div><dt>سعر البيع</dt><dd data-testid="product-price">{selected.isIngredient ? '—' : selected.status === 'PendingPricing' ? 'بانتظار التسعير' : formatCurrency(selected.salePrice, digits)}</dd></div><div><dt>المخزون</dt><dd>{selected.trackStock ? formatDigits(selected.stockQuantity, digits) : 'غير متتبع'}{selected.trackStock && selected.stockQuantity < selected.minStock && <strong className="calm-danger"> · قليل في المخزون</strong>}</dd></div><div><dt>حد التحذير</dt><dd>{formatDigits(selected.minStock, digits)}</dd></div></dl>
      <DrawerMore><dl className="calm-detail-list"><div><dt>أضافه</dt><dd data-testid="product-created-by">{selected.createdById ? (users.data?.[selected.createdById] ?? '—') : '—'}</dd></div><div><dt>تاريخ الإضافة</dt><dd data-testid="product-created-at">{selected.createdAt ? when(selected.createdAt, timezone) : '—'}</dd></div><div><dt>الباركود</dt><dd><bdi>{selected.barcode ?? '—'}</bdi></dd></div><div><dt>الفئة</dt><dd>{selected.category}</dd></div><div><dt>تكلفة الشراء</dt><dd data-testid="product-cost">{selected.avgCost > 0 ? formatCurrency(selected.avgCost, digits) : 'بدون تكلفة'}</dd></div>
        <div><dt>ربح القطعة</dt><dd data-testid="product-profit" className={selected.avgCost > 0 && selected.salePrice > 0 && selected.salePrice < selected.avgCost ? 'calm-danger' : ''}>{selected.avgCost > 0 && selected.salePrice > 0 ? formatCurrency(selected.salePrice - selected.avgCost, digits) : '—'}</dd></div>
        <div><dt>الهامش</dt><dd data-testid="product-margin" className={selected.avgCost > 0 && selected.salePrice < selected.avgCost ? 'calm-danger' : ''}>{selected.avgCost > 0 && selected.salePrice > 0 ? `${formatDigits(String(Math.round(((selected.salePrice - selected.avgCost) / selected.salePrice) * 10000) / 100), digits)}%` : '—'}</dd></div>
        <div><dt>سعر الستاف</dt><dd data-testid="product-staff-price" className={selected.staffPrice != null && selected.avgCost > 0 && selected.staffPrice < selected.avgCost ? 'calm-danger' : ''}>{selected.staffPrice != null ? formatCurrency(selected.staffPrice, digits) : '—'}</dd></div>
      </dl></DrawerMore>
      <div className="calm-device-fields">{[selected].map((p) => <div key={p.id}>
          <Button variant="secondary" size="sm" onClick={() => { setNameFor(nameFor === p.id ? null : p.id); setNewName(p.name) }}>الاسم</Button>{' '}
          <Button variant="secondary" size="sm" onClick={() => { setPriceFor(priceFor === p.id ? null : p.id); setPrice(p.status === 'PendingPricing' ? '' : String(p.salePrice)); setReason('') }}>السعر</Button>{' '}
          <Button variant="secondary" size="sm" onClick={() => { setStaffPriceFor(staffPriceFor === p.id ? null : p.id); setStaffPrice(p.staffPrice != null ? String(p.staffPrice) : '') }}>الستاف</Button>{' '}
          <Button variant="secondary" size="sm" onClick={() => { setPackFor(packFor === p.id ? null : p.id); setPackName(p.packName ?? ''); setPackSize(p.packSize != null ? String(p.packSize) : '') }}>العبوة</Button>{' '}
          <Button variant="secondary" size="sm" onClick={() => { setThresholdFor(thresholdFor === p.id ? null : p.id); setThreshold(String(p.minStock)) }}>حد التحذير</Button>{' '}
          <Button variant="secondary" size="sm" disabled={busy} onClick={async () => { if (await confirm({ title: p.status === 'Disabled' ? 'تفعيل منتج' : 'تعطيل منتج', danger: p.status !== 'Disabled', confirmLabel: p.status === 'Disabled' ? 'تفعيل' : 'تعطيل', message: p.status === 'Disabled'
              ? `تفعيل ${p.name}؟ هيرجع يظهر للبيع بسعره الحالي.`
              : `تعطيل ${p.name}؟ مش هيظهر للكاشير ومش هينفع يتباع، وكل سجله (المبيعات والتوريد والحركات) بيفضل زي ما هو، وتقدر ترجعه في أي وقت.` })) void run(() => setProductEnabled(token, p.id, p.status === 'Disabled'), p.status === 'Disabled' ? 'تم تفعيل المنتج.' : 'تم تعطيل المنتج.') }}>{p.status === 'Disabled' ? 'تفعيل' : 'تعطيل'}</Button>{' '}
          <Button variant="secondary" size="sm" disabled={busy} onClick={async () => { if (await confirm({ title: p.trackStock ? 'إيقاف تتبع المخزون' : 'تتبع المخزون', confirmLabel: p.trackStock ? 'إيقاف التتبع' : 'تتبع', message: p.trackStock
              ? `إيقاف تتبع مخزون ${p.name}؟ البيع مش هيخصم من رصيده بعد كده، وكل حركاته السابقة بتفضل كما هي.`
              : `تتبع مخزون ${p.name}؟ كل بيعة هيخصم وحدة من رصيده، والكاشير هيتمنع من البيع لو الرصيد خلص. الرصيد الافتتاحي بتدخله انت من توريد المخزون.` })) void run(() => setProductTrackStock(token, p.id, !p.trackStock), p.trackStock ? 'تم إيقاف تتبع المخزون.' : 'تم تفعيل تتبع المخزون.') }}>{p.trackStock ? 'إيقاف التتبع' : 'تتبع المخزون'}</Button>{' '}
          <Button variant="secondary" size="sm" disabled={busy} onClick={async () => { if (await confirm({ title: 'حذف منتج', danger: true, confirmLabel: 'حذف نهائي', message: `حذف ${p.name} نهائيًا؟ المنتج هيتشال من القائمة، وبياناته هتضيع ومش هينفع ترجعه. المسح مسموح بس للمنتج اللي ما اتباعش ولا ليه حركة مخزون ولا داخل في وصفة؛ غير كده هيرفض وهتقدر تعطله.` })) void run(() => deleteProduct(token, p.id), 'تم حذف المنتج.') }}>حذف</Button>{' '}
          <Button variant="secondary" size="sm" onClick={() => { getProductMovements(token, p.id).then((rows) => setMoves({ id: p.id, rows }), (e) => setError(e instanceof Error ? e.message : 'تعذر تحميل الحركات.')) }}>حركات</Button>
          {nameFor === p.id && <div>
            <label>الاسم الجديد <input value={newName} maxLength={150} onChange={(e) => setNewName(e.target.value)} aria-label={`اسم ${p.name} الجديد`} /></label>{' '}
            <Button variant="secondary" size="sm" disabled={busy || newName.trim() === '' || newName.trim() === p.name} onClick={() => {
              const taken = items.find((x) => x.id !== p.id && foldName(x.name) === foldName(newName))
              if (taken) { setError(`الاسم ده موجود بالفعل: ${taken.name}. اختار اسم تاني.`); setErrorDetails(undefined); return }
              void run(() => renameProduct(token, p.id, newName.trim()), 'اتحفظ الاسم الجديد').then((ok) => { if (ok) setNameFor(null) })
            }}>حفظ الاسم</Button>
          </div>}
          {thresholdFor === p.id && <div>
            <label>حد تحذير المخزون <input inputMode="decimal" dir="ltr" value={threshold} onChange={(e) => setThreshold(e.target.value)} aria-label={`حد التحذير ${p.name}`} /></label>{' '}
            <Button variant="secondary" size="sm" disabled={busy || !(Number(threshold) >= 0)} onClick={() => void run(() => setProductStockThreshold(token, p.id, Number(threshold)), 'اتحفظ حد التحذير').then((ok) => { if (ok) setThresholdFor(null) })}>حفظ الحد</Button>
            <p className="subheading">لما المخزون ينزل تحت الرقم ده، المنتج يتعلّم «قليل في المخزون» ويظهر في لوحة الإدارة.</p>
          </div>}
          {packFor === p.id && <div>
            <label>اسم العبوة <input value={packName} maxLength={30} onChange={(e) => setPackName(e.target.value)} aria-label={`عبوة ${p.name}`} placeholder="كرتونة، شيكارة، علبة" /></label>{' '}
            <label>حجم العبوة ({p.unit}) <input inputMode="decimal" value={packSize} onChange={(e) => setPackSize(e.target.value)} aria-label={`حجم عبوة ${p.name}`} placeholder="مثال: 1000" /></label>{' '}
            <Button variant="secondary" size="sm" disabled={busy || (packName.trim() !== '') !== (packSize.trim() !== '') || (packSize.trim() !== '' && !(Number(packSize) > 0))} onClick={() => void run(() => setProductPack(token, p.id, packName.trim() === '' ? null : packName.trim(), packSize.trim() === '' ? null : Number(packSize)), packName.trim() === '' ? 'اتشالت العبوة.' : 'اتحفظت العبوة.').then((ok) => { if (ok) setPackFor(null) })}>حفظ</Button>
          </div>}
          {staffPriceFor === p.id && <div>
            <label>سعر الستاف <input inputMode="decimal" value={staffPrice} onChange={(e) => setStaffPrice(e.target.value)} aria-label={`سعر الستاف ${p.name}`} placeholder="فاضي يعني سعر البيع" /></label>{' '}
            <Button variant="secondary" size="sm" disabled={busy || (staffPrice.trim() !== '' && !(Number(staffPrice) >= 0))} onClick={() => void run(() => setProductStaffPrice(token, p.id, staffPrice.trim() === '' ? null : Number(staffPrice)), 'تم حفظ سعر الستاف.').then((ok) => { if (ok) setStaffPriceFor(null) })}>حفظ</Button>
          </div>}
          {priceFor === p.id && <div>
            <label>السعر الجديد <input inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} aria-label={`سعر ${p.name}`} /></label>{' '}
            <label>السبب <input value={reason} onChange={(e) => setReason(e.target.value)} aria-label={`سبب تغيير سعر ${p.name}`} /></label>{' '}
            <Button variant="secondary" size="sm" disabled={busy || !reason.trim() || !(Number(price) >= 0) || price.trim() === ''} onClick={async () => { if (await confirm({ title: 'تغيير السعر', message: `تغيير سعر ${p.name} إلى ${price}؟`, confirmLabel: 'حفظ السعر' })) void run(() => setProductPrice(token, p.id, Number(price), reason.trim()), 'تم حفظ السعر.').then((ok) => { if (ok) setPriceFor(null) }) }}>حفظ</Button>
          </div>}
      </div>)}</div>
    {moves && moves.id === selected.id && <div><h2>حركات المخزون</h2>{moves.rows.length === 0 ? <p>لا توجد حركات.</p> : <div className="admin-table-scroll"><table className="admin-data-table">
      <thead><tr><th scope="col">الوقت</th><th scope="col">النوع</th><th scope="col">التغير</th><th scope="col">الرصيد بعد</th><th scope="col">السبب</th></tr></thead>
      <tbody>{moves.rows.map((m) => <tr key={m.id}><td>{when(m.createdAt, timezone)}</td><td>{stockMovementLabel(m.type)}{(m.correctedQuantity ?? 0) > 0 && <small className="subheading calm-block">تم التصحيح · خُصم {formatDigits(String(m.correctedQuantity), digits)} من الكمية الأصلية</small>}</td><td>{formatDigits(String(m.qtyDelta), digits)}</td><td>{formatDigits(String(m.balanceAfter), digits)}</td><td>{m.reason}</td></tr>)}</tbody>
    </table></div>}</div>}
    </Drawer>}

  </div>
}

/** Stock receipts review. Approve, or reject with an explicit money outcome the Admin must choose (ReverseCash is preselected). */
export function AdminInventory({ token, digits, timezone }: Props) {
  const confirm = useConfirm()
  const [revision, setRevision] = useState(0)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const state = useLoad<{ receipts: ApiReceipt[]; products: ApiProduct[] }>(async () => {
    const [receipts, products] = await Promise.all([listStockReceipts(token), listAllProducts(token, undefined, false, true)])
    return { receipts, products }
  }, [token, revision])
  const [rejectFor, setRejectFor] = useState<string | null>(null)
  const [reason, setReason] = useState('')
  const [outcome, setOutcome] = useState<ReceiptRejectionOutcomeName | ''>('ReverseCash')
  const toast = useToast()
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [busy, setBusy] = useState(false)
  const [query, setQuery] = useState('')
  const [statusFilter, setStatusFilter] = useState('')
  const names = new Map((state.data?.products ?? []).map((p) => [p.id, p.name]))

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await action(); toast.success(done); setRevision((r) => r + 1); return true }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تنفيذ العملية.'); setErrorDetails(rawErrorDetails(e)); return false }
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
    if (await run(() => rejectReceipt(token, r.id, { reason: reason.trim(), outcome, cashReturnShiftId }), 'تم عكس التوريد.')) { setRejectFor(null); setReason(''); setOutcome('ReverseCash') }
  }
  const receipts = state.data?.receipts ?? []
  const q = query.trim().toLocaleLowerCase('ar')
  const visible = receipts.filter((r) => (!statusFilter || r.status === statusFilter) && (!q || `${r.supplierName ?? ''} ${r.invoiceReference ?? ''}`.toLocaleLowerCase('ar').includes(q)))
  const selected = receipts.find((r) => r.id === selectedId)
  return <div className={`admin-page-content ${styles.screen} ${inv.colsInventory}`}>
    <PageHeader title="المخزون" description="مراجعة استلامات البضاعة. الموافقة والرفض عمليات مسجلة في التدقيق." />
    <div className={styles.toolbar}>
      <label className={styles.search}><Search aria-hidden="true" /><span className="sr-only">البحث في الاستلامات</span><input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="ابحث بالمورد أو مرجع الفاتورة" aria-label="بحث في الاستلامات" /></label>
      <label className={styles.filter}>الحالة<select value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)} aria-label="تصفية حسب حالة الاستلام"><option value="">الكل</option><option value="Pending">بانتظار المراجعة</option><option value="Approved">معتمد</option><option value="Rejected">مرفوض</option></select></label>
      <span className={styles.spacer} />
      <span className={styles.count}>{visible.length} من {receipts.length}</span>
    </div>
        {!selected && error && <p role="alert" className="admin-login-error">{error}</p>}{!selected && error && <ErrorDetails text={errorDetails} />}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && receipts.length === 0 && <Empty title="لا توجد استلامات" description="تظهر استلامات البضاعة هنا للمراجعة بعد تسجيلها." />}
    {!state.loading && !state.error && receipts.length > 0 && visible.length === 0 && <p className={styles.count}>لا يوجد استلام مطابق للبحث أو الحالة المختارة.</p>}
    {visible.length > 0 && <div className={styles.list}>
      <div className={styles.head}><span>التاريخ</span><span>المورد</span><span>المرجع</span><span>الأصناف</span><span>الإجمالي</span><span>الحالة</span><span /></div>
      {visible.map((r) => <article key={r.id} className={`calm-device-row ${styles.row}`}>
        <span className={inv.muted}>{when(r.createdAt, timezone)}</span>
        <strong className={styles.name} title={r.supplierName ?? undefined}>{r.supplierName ?? 'مورد غير مسجل'}</strong>
        <span className={inv.muted} title={r.invoiceReference ?? '—'}><bdi>{r.invoiceReference ?? '—'}</bdi></span>
        <span className={styles.num}>{formatDigits(String(r.items.length), digits)}</span>
        <span className={styles.num}>{formatCurrency(r.totalCost, digits)}</span>
        <span className={styles.statusCell}><Badge tone={r.status === 'Approved' ? 'success' : r.status === 'Rejected' ? 'danger' : 'warning'}>{receiptStatus(r.status)}</Badge></span>
        <span className={styles.action}><Button variant="secondary" size="sm" onClick={() => { setSelectedId(r.id); setRejectFor(null); setReason(''); setOutcome('ReverseCash') }}>تفاصيل</Button></span>
      </article>)}
    </div>}
    {selected && <Drawer title="تفاصيل الاستلام" onClose={() => { setSelectedId(null); setRejectFor(null) }}>
      {error && <p role="alert" className="calm-danger">{error}</p>}{error && <ErrorDetails text={errorDetails} />}
      <dl className="calm-detail-list"><div><dt>المورد</dt><dd>{selected.supplierName ?? 'مورد غير مسجل'}</dd></div><div><dt>الحالة</dt><dd>{receiptStatus(selected.status)}</dd></div><div><dt>الإجمالي</dt><dd>{formatCurrency(selected.totalCost, digits)}</dd></div><div><dt>الوقت</dt><dd>{when(selected.createdAt, timezone)}</dd></div></dl>
      <DrawerMore>{selected.invoiceReference && <p>مرجع الفاتورة: {selected.invoiceReference}</p>}{selected.rejectionReason && <p>سبب العكس: {selected.rejectionReason}</p>}<div className="record-table-wrap"><table className="record-table" aria-label="بنود الاستلام">
          <thead><tr><th scope="col">الصنف</th><th scope="col">الكمية</th><th scope="col">سعر الوحدة</th></tr></thead>
          <tbody>{selected.items.map((it, i) => <tr key={i}>
            <td>{names.get(it.productId) ?? 'منتج'}</td>
            <td className="num">{formatDigits(String(it.quantity), digits)}</td>
            <td className="num">{formatCurrency(it.unitCost, digits)}</td>
          </tr>)}</tbody>
        </table></div></DrawerMore>
      {[selected].map((r) => <div key={r.id} className="calm-device-fields">
      {(r.status === 'Approved' || r.status === 'Pending') && <>
        <Button variant="secondary" size="sm" disabled={busy} onClick={() => { setRejectFor(rejectFor === r.id ? null : r.id); setReason(''); setOutcome('ReverseCash') }}>عكس التوريد</Button>
        {rejectFor === r.id && <div>
          <label>سبب العكس <input value={reason} onChange={(e) => setReason(e.target.value)} aria-label="سبب العكس" /></label>
          <fieldset><legend>مصير المبلغ (الافتراضي: تعود للدرج)</legend>
            <label><input type="radio" name={`o-${r.id}`} checked={outcome === 'ReverseCash'} onChange={() => setOutcome('ReverseCash')} /> تعود النقدية إلى الخزينة المفتوحة حاليًا</label>{' '}
            <label><input type="radio" name={`o-${r.id}`} checked={outcome === 'ChargeToStaff'} onChange={() => setOutcome('ChargeToStaff')} /> لا تعود نقدية ويُسجَّل العجز باسم الموظف في سجل المراجعة (لا يُخصم من مرتبه تلقائيًا)</label>
          </fieldset>
          <Button variant="secondary" size="sm" disabled={busy || !outcome || !reason.trim()} onClick={() => void reject(r)}>تأكيد العكس</Button>
        </div>}
      </>}

      </div>)}
    </Drawer>}

  </div>
}
