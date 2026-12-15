'use client'

import { ALL_CATEGORIES } from '@/lib/categories'
import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { Plus } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { correctIntake, createProduct, createStockReceipt, listAllProducts, getProductMovements, listStockReceipts, newIdempotencyKey, type ApiProduct, type ApiReceipt, type ApiStockMovement } from '@/lib/ghost-api'
import { parseMoney, formatMoney as money } from '@/lib/money'
import { getSupplierNames } from '@/lib/api-suppliers'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { formatDayTime, VENUE_TZ } from '@/lib/dates'
import { INTAKE_TABS, intakeEffectiveTab, intakeMatches, intakeTabCounts, intakeTabRows, nextIntakeOption, otherIntakeTab, type IntakeTab } from '@/lib/intake-picker'
import { rawPackageEntry, rawTotalWeightEntry, rawPieceEntry, receiptKind, receiptBelongsToTab } from '@/lib/intake-raw'

const qty = (v: number) => new Intl.NumberFormat('ar-EG-u-nu-latn', { maximumFractionDigits: 3, signDisplay: 'negative' }).format(v)
const when = (iso: string) => formatDayTime(iso, VENUE_TZ)

/**
 * Staff stock intake: register received goods (existing product), see own receipts, correct a mistaken quantity.
 * Entries are never edited or deleted. A correction is a new linked entry with a mandatory reason and only removes stock.
 * A staff receipt never touches the drawer: the cost is recorded for the Admin to settle.
 */
export function StaffIntake({ token, shiftId, onOpenShift, isAdmin = false }: { token: string; shiftId: string | null; onOpenShift?: () => void; isAdmin?: boolean }) {
  const [products, setProducts] = useState<ApiProduct[]>([])
  const [receipts, setReceipts] = useState<ApiReceipt[]>([])
  const [productId, setProductId] = useState('')
  const [productQuery, setProductQuery] = useState('')
  const [productOpen, setProductOpen] = useState(false)
  const [activeOption, setActiveOption] = useState(-1)
  const [chosenTab, setChosenTab] = useState<IntakeTab>('ingredients')
  const [submitError, setSubmitError] = useState('')
  const submitRef = useRef<HTMLButtonElement | null>(null)
  const [quantity, setQuantity] = useState('')
  const [unitCost, setUnitCost] = useState('')
  // Three ways to write down a delivery: by the pack (كرتونة of 12), by a net weighed quantity at the total paid,
  // or the plain quantity + unit cost. The server turns packs and totals into one quantity and one unit cost.
  const [mode, setMode] = useState<'unit' | 'pack' | 'weighed'>('unit')
  const [packsInput, setPacksInput] = useState('')
  const [packCostInput, setPackCostInput] = useState('')
  const [netQty, setNetQty] = useState('')
  // توريد خامات has its own shape: packages with a net weight and a package price, or pieces with a piece price.
  const [rawMode, setRawMode] = useState<'package' | 'pieces'>('package')
  const [netIsTotal, setNetIsTotal] = useState(false)
  const [piecesInput, setPiecesInput] = useState('')
  const [piecePriceInput, setPiecePriceInput] = useState('')
  const [totalPaidInput, setTotalPaidInput] = useState('')
  const costWarned = useRef<string | null>(null)
  const [supplier, setSupplier] = useState('')
  const [supplierNames, setSupplierNames] = useState<string[]>([])
  const [invoiceRef, setInvoiceRef] = useState('')
  const [payMode, setPayMode] = useState<'credit' | 'cash' | 'treasury' | 'opening'>('credit')
  const [notes, setNotes] = useState('')
  const [busy, setBusy] = useState(false)
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const [error, setError] = useState('')
  const [movements, setMovements] = useState<ApiStockMovement[]>([])
  const [corrQty, setCorrQty] = useState<Record<string, string>>({})
  const [corrReason, setCorrReason] = useState<Record<string, string>>({})
  const [key, setKey] = useState(0)
  const [np, setNp] = useState({ name: '', category: '', unit: 'قطعة', barcode: '' })
  async function addNewProduct(e: FormEvent) {
    e.preventDefault()
    setError(''); setErrorDetails(undefined)
    if (!np.name.trim() || !np.category.trim() || !np.unit.trim()) { setError('اكتب اسم المنتج وفئته ووحدته.'); return }
    const norm = (t: string) => t.replace(/\s+/g, ' ').trim().toLowerCase()
    const dup = products.find((x) => norm(x.name) === norm(np.name) || (np.barcode.trim() !== '' && x.barcode === np.barcode.trim()))
    if (dup) { setError(`المنتج موجود بالفعل: ${dup.name}. اخترْه من القائمة بدل إضافته مرة ثانية.`); return }
    setBusy(true)
    try {
      const created = await createProduct(token, { name: np.name.trim(), category: np.category.trim(), unit: np.unit.trim(), barcode: np.barcode.trim() || undefined, trackStock: true })
      setNp({ name: '', category: '', unit: 'قطعة', barcode: '' })
      setKey((k) => k + 1)
      setProductId(created.id)
      setProductQuery(created.name)
      setProductOpen(false)
      toast.success('تمت إضافة المنتج. اختر كميته وتكلفته أدناه. سعر البيع يحدده المدير قبل أن يمكن بيعه.')
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر إضافة المنتج.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }
  // One key per delivery. A retry of the same content (timeout, double tap) reuses it so the server records it once.
  const receiptKeyRef = useRef<{ signature: string; key: string } | null>(null)

  useEffect(() => {
    let cancelled = false
    // Only what can really be received: a made drink (one with a recipe) is prepared in the shop, never delivered.
    Promise.all([listAllProducts(token, undefined, true, true), listStockReceipts(token), getSupplierNames(token).catch(() => [] as string[])])
      .then(([p, r, names]) => { if (!cancelled) { setProducts(p.filter((x) => x.status !== 'Disabled')); setReceipts(r); setSupplierNames(names) } })
      .catch((e: unknown) => { if (!cancelled) setError(e instanceof Error ? e.message : 'تعذر تحميل البيانات.') })
    return () => { cancelled = true }
  }, [token, key])

  const loadMovements = useCallback(async (id: string) => {
    if (!id) { setMovements([]); return }
    try { setMovements((await getProductMovements(token, id)).filter((m) => m.type === 'Purchase')) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تحميل الحركات.'); setErrorDetails(rawErrorDetails(e)) }
  }, [token])

  useEffect(() => { const t = setTimeout(() => { void loadMovements(productId) }, 0); return () => clearTimeout(t) }, [productId, loadMovements, key])

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(''); setSubmitError(''); setErrorDetails(undefined)
    if (!shiftId) { setError('افتح شيفت أولًا لتسجيل التوريد.'); return }
    if (!productId) { setError('اختر المنتج.'); return }
    const picked = products.find((x) => x.id === productId)
    if (tab === 'ingredients') {
      if (rawMode === 'pieces') {
        if (!(parseMoney(piecesInput) > 0)) { setError('اكتب عدد القطع المستلمة.'); return }
        if (!(parseMoney(piecePriceInput) >= 0)) { setError('سعر القطعة غير صحيح.'); return }
      } else {
        if (!(parseMoney(packsInput) > 0)) { setError('اكتب عدد العبوات.'); return }
        if (!(parseMoney(netQty) > 0)) { setError(netIsTotal ? 'اكتب الوزن الصافي الكلي.' : 'اكتب الوزن الصافي للعبوة الواحدة.'); return }
        if (!(parseMoney(packCostInput) >= 0)) { setError('سعر العبوة غير صحيح.'); return }
      }
    } else if (mode === 'pack') {
      const n = parseMoney(packsInput); const pc = parseMoney(packCostInput)
      if (!picked?.packSize || picked.packSize <= 0) { setError('المنتج ده مالهوش حجم عبوة. حدّده من شاشة المنتجات الأول، أو سجّل التوريد بالكمية العادية.'); return }
      if (!(n > 0)) { setError('عدد العبوات يجب أن يكون أكبر من صفر.'); return }
      if (!(pc >= 0)) { setError('تكلفة العبوة غير صحيحة.'); return }
    } else if (mode === 'weighed') {
      if (!(parseMoney(netQty) > 0)) { setError('الكمية الصافية يجب أن تكون أكبر من صفر.'); return }
      if (!(parseMoney(totalPaidInput) >= 0)) { setError('الإجمالي المدفوع غير صحيح.'); return }
    } else {
      if (!(parseMoney(quantity) > 0)) { setError('الكمية يجب أن تكون أكبر من صفر.'); return }
      if (!(parseMoney(unitCost) >= 0)) { setError('التكلفة غير صحيحة.'); return }
    }
    const { q, cost: c } = entry
    if (q > 100000) { setError('الكمية أكبر من المعقول. راجع الرقم.'); return }
    if (c > 1000000) { setError('التكلفة أكبر من المعقول. راجع الرقم.'); return }
    const costSignature = `${productId}|${c}`
    if (picked && picked.salePrice > 0 && c >= picked.salePrice && costWarned.current !== costSignature) {
      costWarned.current = costSignature
      setError(`تكلفة الوحدة (${money(c)}) أعلى من أو تساوي سعر البيع (${money(picked.salePrice)}). راجع الرقم، وإن كان صحيحًا اضغط تسجيل مرة ثانية.`)
      return
    }
    if (payMode === 'credit' && !supplier.trim()) { setError('اكتب اسم المورد للشراء الآجل (إجباري).'); return }
    // An opening balance is the goods already on the shelf: no supplier, and its cost is what makes the stock value real.
    if (payMode === 'opening' && !(c > 0)) { setError('الرصيد الافتتاحي محتاج تكلفة الوحدة: التكلفة دي هي اللي بتخلي قيمة المخزون صح.'); return }
    if (!invoiceRef.trim() && !notes.trim()) { setError('اكتب رقم الفاتورة أو سبب/ملاحظة التوريد (إجباري).'); return }
    setBusy(true)
    try {
      const signature = JSON.stringify([shiftId, payMode, supplier.trim(), invoiceRef.trim(), notes.trim(), productId, tab, mode, rawMode, netIsTotal, q, c, packsInput, packCostInput, netQty, totalPaidInput, piecesInput, piecePriceInput])
      if (receiptKeyRef.current?.signature !== signature) receiptKeyRef.current = { signature, key: newIdempotencyKey() }
      const r = await createStockReceipt(token, { onCredit: payMode === 'credit', isOpening: payMode === 'opening', paymentTerms: payMode === 'treasury' ? 'PaidFromTreasury' : undefined, shiftId, supplierName: supplier.trim() || undefined, invoiceReference: invoiceRef.trim() || undefined, notes: notes.trim() || undefined, idempotencyKey: receiptKeyRef.current.key, items: [{ productId, quantity: q, unitCost: c,
        ...(tab === 'ingredients' ? { totalCost: entry.total } : {}),
        ...(tab !== 'ingredients' && mode === 'pack' ? { packs: parseMoney(packsInput), packCost: parseMoney(packCostInput) } : {}),
        ...(tab !== 'ingredients' && mode === 'weighed' ? { totalCost: parseMoney(totalPaidInput) } : {}) }] })
      receiptKeyRef.current = null
      const added = products.find((x) => x.id === productId)
      toast.success(`تم تسجيل التوريد: ${added?.name ?? 'المنتج'} × ${q}، الإجمالي ${money(r.totalCost)}. حالة الإيصال: ${({ Pending: 'بانتظار الموافقة', Approved: 'مسجل', Rejected: 'معكوس' } as Record<string, string>)[r.status] ?? 'قيد المراجعة'}. يظهر في «آخر التوريدات» أدناه.`)
      window.scrollTo({ top: 0, behavior: 'smooth' })
      setQuantity(''); setUnitCost(''); setPacksInput(''); setPackCostInput(''); setNetQty(''); setTotalPaidInput(''); setPiecesInput(''); setPiecePriceInput(''); setInvoiceRef(''); setNotes('')
      setKey((k) => k + 1)
    } catch (err) { const text = err instanceof Error ? err.message : 'تعذر تسجيل التوريد.'; setError(text); setSubmitError(text); setErrorDetails(rawErrorDetails(err)); submitRef.current?.scrollIntoView({ block: 'center', behavior: 'smooth' }) }
    finally { setBusy(false) }
  }

  async function correct(m: ApiStockMovement) {
    setError(''); setErrorDetails(undefined)
    const q = Number(corrQty[m.id]); const reason = (corrReason[m.id] ?? '').trim()
    if (!(q > 0)) { setError('اكتب الكمية المراد خصمها.'); return }
    if (q > m.qtyDelta - (m.correctedQuantity ?? 0)) { setError(`لا يمكن خصم أكثر من الكمية الموردة (${qty(m.qtyDelta - (m.correctedQuantity ?? 0))}).`); return }
    if (reason.length < 3) { setError('اكتب سبب التصحيح (إجباري).'); return }
    setBusy(true)
    try {
      await correctIntake(token, m.id, q, reason, shiftId ?? undefined)
      toast.success('تم تسجيل التصحيح كحركة مرتبطة. الحركة الأصلية لم تتغير ولا يوجد رد نقدي تلقائي.')
      setCorrQty((p) => ({ ...p, [m.id]: '' })); setCorrReason((p) => ({ ...p, [m.id]: '' }))
      setKey((k) => k + 1)
    } catch (err) { setError(err instanceof Error ? err.message : 'تعذر التصحيح.'); setErrorDetails(rawErrorDetails(err)) }
    finally { setBusy(false) }
  }

  // The list opens whole on focus (owner's screenshot, 5 Dec 2026): an empty box that showed nothing read as "there is
  // no list, and خامات and منتجات are the same thing". Typing narrows it. Matching lives in lib/intake-picker.ts, tested.
  const matches = intakeMatches(products, productQuery)
  const tabCounts = intakeTabCounts(matches)
  const tab = intakeEffectiveTab(chosenTab, tabCounts)
  const flatOptions = intakeTabRows(matches, tab)
  const pickedProduct = products.find((p) => p.id === productId)
  // What this delivery will actually add to stock and what one unit of it costs, whatever way it was written down.
  const entry = (() => {
    if (tab === 'ingredients') {
      const packs = parseMoney(packsInput) || 0
      const packPrice = parseMoney(packCostInput) || 0
      const net = parseMoney(netQty) || 0
      const raw = rawMode === 'pieces'
        ? rawPieceEntry(parseMoney(piecesInput) || 0, parseMoney(piecePriceInput) || 0)
        : netIsTotal ? rawTotalWeightEntry(packs, net, packPrice) : rawPackageEntry(packs, net, packPrice)
      return { q: raw.quantity, cost: raw.unitCost, total: raw.total }
    }
    if (mode === 'pack') {
      const n = parseMoney(packsInput); const pc = parseMoney(packCostInput); const size = pickedProduct?.packSize ?? 0
      const q = size > 0 ? Math.round(n * size * 1000) / 1000 : 0
      return { q, cost: q > 0 ? Math.round((n * pc / q) * 10000) / 10000 : 0, total: Math.round(n * pc * 100) / 100 }
    }
    if (mode === 'weighed') {
      const q = parseMoney(netQty); const paid = parseMoney(totalPaidInput)
      return { q, cost: q > 0 ? Math.round((paid / q) * 10000) / 10000 : 0, total: paid }
    }
    const q = parseMoney(quantity); const c = parseMoney(unitCost)
    return { q, cost: c, total: Math.round(q * c * 100) / 100 }
  })()

  return (
    <section className="panel" aria-label="توريد المخزون">
      <div className="panel-heading"><div><h2>توريد المخزون</h2><p>سجّل البضاعة المستلمة. لا يمكن تعديل أو حذف أي توريد، والتصحيح يتم بحركة مرتبطة بسبب.</p></div></div>
      {!shiftId && <Alert variant="warning">لا يمكن تسجيل توريد قبل فتح الشيفت، لأن التوريد يُسجَّل على الشيفت المفتوح. {onOpenShift && <button type="button" className="link-button" onClick={onOpenShift}>افتح شيفتك الآن ←</button>} يمكنك إضافة منتج جديد بدون شيفت.</Alert>}
      {error && <Alert variant="warning"><div>{error}<ErrorDetails text={errorDetails} /></div></Alert>}
      {/* Two separate intakes on one page: ready products as they are received today, and raw materials by package and net weight.
          Both go through the same receipt endpoint and the same ledger; only the way the delivery is written down differs. */}
      <div className="intake-page-tabs" role="tablist" aria-label="نوع التوريد">
        {INTAKE_TABS.map((t) => (
          <button key={t.id} type="button" role="tab" aria-selected={tab === t.id} data-testid={`intake-page-tab-${t.id}`}
            onClick={() => { setChosenTab(t.id); setProductId(''); setProductQuery(''); setProductOpen(false); setActiveOption(-1) }}>
            {t.id === 'ingredients' ? 'توريد خامات' : 'توريد منتجات'}
          </button>
        ))}
      </div>
      {tab === 'ready' && <details className="intake-details">
        <summary><Plus size={16} /> منتج جديد غير موجود في القائمة؟</summary>
        <form className="intake-new" aria-label="منتج جديد" onSubmit={(e) => void addNewProduct(e)}>
          <label>اسم المنتج<input value={np.name} onChange={(e) => setNp({ ...np, name: e.target.value })} /></label>
          <label>الفئة<select value={np.category} onChange={(e) => setNp({ ...np, category: e.target.value })}><option value="">اختر الفئة</option>{ALL_CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}</select></label>
          <label>الوحدة<input value={np.unit} onChange={(e) => setNp({ ...np, unit: e.target.value })} /></label>
          <label>الباركود (اختياري)<input dir="ltr" value={np.barcode} onChange={(e) => setNp({ ...np, barcode: e.target.value })} /></label>
          <button type="submit" disabled={busy}>إضافة المنتج</button>
        </form>
        <p>سعر البيع وحد التنبيه يحددهما المدير بعد الإضافة.</p>
      </details>}
      {tab === 'ingredients' && <p className="subheading intake-wide" data-testid="raw-new-hint">الخامة الجديدة يضيفها المدير من شاشة المكونات، وبعدها تظهر هنا بالتوريد.</p>}
      <form onSubmit={submit} className="intake-form">
        <h3 className="intake-title">{tab === 'ingredients' ? 'تسجيل توريد خامات' : 'تسجيل توريد منتجات'}</h3>
        <div className="intake-wide intake-picker">
          <label htmlFor="intake-product-search">الخامة أو المنتج</label>
          {/* Searchable by name (Arabic-safe): the list is long, a plain dropdown meant scrolling past 200 items. */}
          <input id="intake-product-search" role="combobox" aria-expanded={productOpen} aria-controls="intake-product-options"
            placeholder="اختر من القائمة أو اكتب أول حروف الاسم" value={productQuery} autoComplete="off"
            onFocus={() => { setProductOpen(true); setActiveOption(-1) }}
            onChange={(e) => { setProductQuery(e.target.value); setProductOpen(true); setProductId(''); setActiveOption(-1) }}
            onKeyDown={(e) => {
              if (e.key === 'ArrowDown') { e.preventDefault(); setProductOpen(true); setActiveOption((i) => nextIntakeOption(i, flatOptions.length, 'ArrowDown')) }
              else if (e.key === 'ArrowUp') { e.preventDefault(); setActiveOption((i) => nextIntakeOption(i, flatOptions.length, 'ArrowUp')) }
              else if (e.key === 'Enter' && productOpen && activeOption >= 0 && flatOptions[activeOption]) {
                e.preventDefault()
                const p = flatOptions[activeOption]
                setProductId(p.id); setProductQuery(p.name); setProductOpen(false); setActiveOption(-1)
                setMode(p.packSize && p.packSize > 0 ? 'pack' : 'unit')
              } else if ((e.key === 'ArrowLeft' || e.key === 'ArrowRight') && productOpen) { e.preventDefault(); setChosenTab(otherIntakeTab(tab)); setActiveOption(-1) }
              else if (e.key === 'Escape') { setProductOpen(false) }
            }} />
          {productId && <p className="subheading" data-testid="intake-picked">{products.find((p) => p.id === productId)?.name} · {pickedProduct?.isIngredient ? 'خامة' : 'منتج جاهز'} · الحالي {qty(products.find((p) => p.id === productId)?.stockQuantity ?? 0)}</p>}
          {productOpen && (
            <div className="intake-dropdown">
              <div className="intake-tabs" role="tablist" aria-label="نوع الصنف">
                {INTAKE_TABS.map((t) => (
                  <button key={t.id} type="button" role="tab" aria-selected={tab === t.id} data-testid={`intake-group-${t.label}`}
                    onMouseDown={(e) => e.preventDefault()}
                    onClick={() => { setChosenTab(t.id); setActiveOption(-1) }}>
                    <span>{t.label}</span><b>{tabCounts[t.id]}</b>
                  </button>
                ))}
              </div>
              <div className="intake-options" id="intake-product-options" role="listbox" aria-label={INTAKE_TABS.find((t) => t.id === tab)?.label}>
                {flatOptions.length === 0 && <p className="subheading">{productQuery.trim() ? 'لا يوجد خامة أو منتج بهذا الاسم. تأكد من الاسم أو أضِفه كمنتج جديد.' : 'لا توجد خامات أو منتجات مسجلة بعد.'}</p>}
                {flatOptions.map((p) => (
                  <button key={p.id} type="button" role="option" aria-selected={p.id === productId} className={flatOptions[activeOption]?.id === p.id ? 'is-active' : undefined} data-testid="intake-option"
                    onMouseDown={(e) => e.preventDefault()}
                    onClick={() => { setProductId(p.id); setProductQuery(p.name); setProductOpen(false); setMode(p.packSize && p.packSize > 0 ? 'pack' : 'unit') }}>
                    <span>{p.name}</span><small>الحالي {qty(p.stockQuantity)}{!p.isIngredient && p.status === 'PendingPricing' ? ' · بانتظار تسعير المدير' : ''}{p.packSize ? ` · ${p.packName ?? 'عبوة'} ${qty(p.packSize)} ${p.unit}` : ''}</small>
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>
        {tab === 'ingredients' ? <>
          {/* الوزن الصافي، سعر العبوة، عدد العبوات أو القطع، والفلوس: the four things he named, in that order. */}
          <div className="intake-wide intake-mode" role="group" aria-label="طريقة إدخال توريد الخامة">
            <button type="button" aria-pressed={rawMode === 'package'} data-testid="raw-mode-package" onClick={() => setRawMode('package')}>بالعبوة والوزن</button>
            <button type="button" aria-pressed={rawMode === 'pieces'} data-testid="raw-mode-pieces" onClick={() => setRawMode('pieces')}>بالقطعة</button>
          </div>
          {rawMode === 'package' && <>
            <label>عدد العبوات<input inputMode="decimal" placeholder="مثال: 3" value={packsInput} onChange={(e) => setPacksInput(e.target.value)} aria-label="عدد العبوات" /></label>
            <label>{netIsTotal ? `الوزن الصافي الكلي (${pickedProduct?.unit ?? 'وحدة'})` : `الوزن الصافي للعبوة (${pickedProduct?.unit ?? 'وحدة'})`}
              <input inputMode="decimal" placeholder={netIsTotal ? 'مثال: 2700' : 'مثال: 900'} value={netQty} onChange={(e) => setNetQty(e.target.value)} aria-label="الوزن الصافي" /></label>
            <label>سعر العبوة (ج.م)<input inputMode="decimal" placeholder="مثال: 240" value={packCostInput} onChange={(e) => setPackCostInput(e.target.value)} aria-label="سعر العبوة" /></label>
            <button type="button" className="link-button intake-wide intake-net-toggle" data-testid="raw-net-toggle" onClick={() => setNetIsTotal((v) => !v)}>
              {netIsTotal ? 'عندي وزن العبوة الواحدة بدلًا من الوزن الكلي' : 'عندي الوزن الكلي بدلًا من وزن العبوة الواحدة'}
            </button>
            <small className="subheading intake-wide">الوزن الصافي هو الصافي بعد التقشير أو التصفية، مش وزن العبوة وهي مليانة. النظام يقسم الفلوس على الصافي ويطلع تكلفة الجرام أو المليلتر.</small>
          </>}
          {rawMode === 'pieces' && <>
            <label>عدد القطع<input inputMode="decimal" placeholder="مثال: 500" value={piecesInput} onChange={(e) => setPiecesInput(e.target.value)} aria-label="عدد القطع" /></label>
            <label>سعر القطعة (ج.م)<input inputMode="decimal" placeholder="مثال: 0.9" value={piecePriceInput} onChange={(e) => setPiecePriceInput(e.target.value)} aria-label="سعر القطعة" /></label>
            <small className="subheading intake-wide">للكوب والأغطية والشاليمو وأي خامة بتتعدّ بالقطعة.</small>
          </>}
        </> : <>
        <div className="intake-wide intake-mode" role="group" aria-label="طريقة إدخال التوريد">
          <button type="button" aria-pressed={mode === 'pack'} data-testid="intake-mode-pack" disabled={!pickedProduct?.packSize} title={pickedProduct?.packSize ? undefined : 'المنتج ده مالهوش حجم عبوة'} onClick={() => setMode('pack')}>بالعبوة{pickedProduct?.packName ? ` (${pickedProduct.packName})` : ''}</button>
          <button type="button" aria-pressed={mode === 'weighed'} data-testid="intake-mode-weighed" onClick={() => setMode('weighed')}>وزن صافٍ + إجمالي مدفوع</button>
          <button type="button" aria-pressed={mode === 'unit'} data-testid="intake-mode-unit" onClick={() => setMode('unit')}>كمية + تكلفة الوحدة</button>
        </div>
        {mode === 'pack' && <>
          <label>عدد العبوات<input inputMode="decimal" placeholder="مثال: 3" value={packsInput} onChange={(e) => setPacksInput(e.target.value)} aria-label="عدد العبوات" /></label>
          <label>تكلفة العبوة (ج.م)<input inputMode="decimal" placeholder="مثال: 240" value={packCostInput} onChange={(e) => setPackCostInput(e.target.value)} aria-label="تكلفة العبوة" /></label>
        </>}
        {mode === 'weighed' && <>
          <label>الكمية الصافية المستلمة ({pickedProduct?.unit ?? 'وحدة'})<input inputMode="decimal" placeholder="مثال: 22.5" value={netQty} onChange={(e) => setNetQty(e.target.value)} aria-label="الكمية الصافية" /></label>
          <label>الإجمالي المدفوع (ج.م)<input inputMode="decimal" placeholder="مثال: 900" value={totalPaidInput} onChange={(e) => setTotalPaidInput(e.target.value)} aria-label="الإجمالي المدفوع" /></label>
          <small className="subheading intake-wide">أدخل الصافي بعد التقشير/التقطيع، مش وزن العبوة زي ما هي. النظام يقسم المبلغ المدفوع على الصافي ويطلع تكلفة الوحدة الصالحة.</small>
        </>}
        {mode === 'unit' && <>
          <label>الكمية المستلمة<input inputMode="decimal" placeholder="مثال: 24" value={quantity} onChange={(e) => setQuantity(e.target.value)} aria-label="الكمية" /></label>
          <label>تكلفة الوحدة (ج.م)<input inputMode="decimal" placeholder="مثال: 15" value={unitCost} onChange={(e) => setUnitCost(e.target.value)} aria-label="تكلفة الوحدة" /></label>
        </>}
        </>}
        <label>طريقة الدفع<select value={payMode} onChange={(e) => setPayMode(e.target.value as 'credit' | 'cash' | 'treasury' | 'opening')} aria-label="طريقة الدفع"><option value="credit">آجل (على حساب المورد)</option><option value="cash">نقدي (من الدرج)</option>{isAdmin && <option value="treasury">من الخزينة (خزنة المكان)</option>}{isAdmin && <option value="opening">رصيد افتتاحي (بضاعة موجودة بالفعل)</option>}</select></label>
        <label>{payMode === 'credit' ? 'اسم المورد (إجباري)' : payMode === 'opening' ? 'اسم المورد (مش مطلوب للرصيد الافتتاحي)' : 'اسم المورد (اختياري)'}<input list="intake-supplier-names" placeholder={supplierNames.length ? 'اختر موردًا أو اكتب اسمًا جديدًا' : 'اسم المورد'} value={supplier} onChange={(e) => setSupplier(e.target.value)} maxLength={150} aria-label="المورد" autoComplete="off" />
          <datalist id="intake-supplier-names">{supplierNames.map((name) => <option key={name} value={name} />)}</datalist>
          <small className="subheading">{supplierNames.length ? `${supplierNames.length} مورد محفوظ، اكتب حروفًا ليظهر الاسم، أو اكتب اسمًا جديدًا` : 'لا يوجد موردون محفوظون بعد؛ أول توريد باسم مورد يحفظه للقائمة'}</small>
        </label>
        <label>رقم فاتورة المورد<input placeholder="مثال: 1042" value={invoiceRef} onChange={(e) => setInvoiceRef(e.target.value)} maxLength={100} aria-label="رقم الفاتورة" /></label>
        <label>ملاحظة (إجبارية لو لا يوجد رقم فاتورة)<input placeholder="سبب أو تفاصيل التوريد" value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={300} aria-label="ملاحظة" /></label>
        {entry.q > 0 ? <p className="subheading intake-wide" data-testid="intake-total">يدخل المخزون: <strong>{qty(entry.q)} {pickedProduct?.unit ?? ''}</strong> · تكلفة الوحدة <strong>{money(entry.cost)}</strong> · إجمالي التوريد <strong>{money(entry.total)}</strong></p> : null}
        <p className="subheading intake-wide">التوريد يُسجَّل معتمدًا فورًا ويظهر في «آخر التوريدات». الآجل يُسجَّل على حساب المورد، والنقدي فقط يُخصم من الدرج.</p>
        {submitError && <Alert variant="warning" className="intake-wide"><div>{submitError}<ErrorDetails text={errorDetails} /></div></Alert>}
        <button ref={submitRef} type="submit" className="primary-button intake-wide" disabled={busy || !shiftId}>تسجيل التوريد</button>
        {!shiftId && <p className="subheading intake-wide" data-testid="intake-blocked">الزر غير متاح لأنه لا يوجد شيفت مفتوح.</p>}
      </form>

      {productId && movements.length > 0 && (
        <div style={{ marginTop: 16 }}>
          <h3>توريدات المنتج المختار (للتصحيح)</h3>
          {movements.map((m) => (
            <div key={m.id} style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center', padding: '6px 0' }}>
              <span>{when(m.createdAt)}</span><span>الكمية الأصلية {qty(m.qtyDelta)}</span>
              {(m.correctedQuantity ?? 0) > 0 && <span className="ui-badge ui-badge--warning" data-testid="intake-corrected">تم التصحيح · خُصم {qty(m.correctedQuantity ?? 0)} · المتبقي {qty(m.qtyDelta - (m.correctedQuantity ?? 0))}</span>}
              <input inputMode="decimal" disabled={m.qtyDelta <= (m.correctedQuantity ?? 0)} placeholder={`كمية الخصم (حتى ${qty(m.qtyDelta - (m.correctedQuantity ?? 0))})`} value={corrQty[m.id] ?? ''} onChange={(e) => setCorrQty((p) => ({ ...p, [m.id]: e.target.value }))} aria-label="كمية التصحيح" />
              <input placeholder="السبب (إجباري)" value={corrReason[m.id] ?? ''} onChange={(e) => setCorrReason((p) => ({ ...p, [m.id]: e.target.value }))} maxLength={300} aria-label="سبب التصحيح" />
              <button type="button" disabled={busy || m.qtyDelta <= (m.correctedQuantity ?? 0)} onClick={() => void correct(m)}>تصحيح</button>
            </div>
          ))}
        </div>
      )}

      <div style={{ marginTop: 16 }}>
        <h3>آخر التوريدات</h3>
        {receipts.length > 20 && <p className="subheading">يظهر آخر 20 توريدا من أصل {receipts.length}.</p>}
        {(() => {
          const kindOf = (r: ApiReceipt) => receiptKind(r.items.map((i) => i.productId), (id) => products.find((p) => p.id === id)?.isIngredient)
          const shown = receipts.filter((r) => receiptBelongsToTab(kindOf(r), tab))
          if (shown.length === 0) return <p className="subheading">{tab === 'ingredients' ? 'لا توجد توريدات خامات.' : 'لا توجد توريدات منتجات.'}</p>
          return shown.slice(0, 20).map((r) => (
          <div key={r.id} style={{ padding: '6px 0' }} data-testid={`receipt-${kindOf(r)}`}>
            <span className="ui-badge ui-badge--neutral">{({ ingredients: 'خامات', ready: 'منتجات', mixed: 'مختلط' } as Record<string, string>)[kindOf(r)]}</span> <strong>{money(r.totalCost)}</strong>{r.paymentTerms === 'Opening' ? <> · <b>رصيد افتتاحي</b></> : r.paymentTerms === 'OnCredit' ? <> · <b>على الحساب (لم تُدفع)</b></> : r.paymentTerms === 'PaidFromTreasury' ? <> · <b>مدفوع من الخزينة</b></> : null} · {({ Pending: 'بانتظار الموافقة', Approved: 'مسجل', Rejected: 'معكوس' } as Record<string, string>)[r.status] ?? r.status} · {when(r.createdAt)}{r.supplierName ? ` · ${r.supplierName}` : ''}{r.invoiceReference ? ` · فاتورة ${r.invoiceReference}` : ''}
          </div>
          ))
        })()}
      </div>
    </section>
  )
}
