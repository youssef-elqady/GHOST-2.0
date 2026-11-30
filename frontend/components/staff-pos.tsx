'use client'

import { useEffect, useMemo, useRef, useState } from 'react'
import { CupSoda, TriangleAlert, Minus, Plus, Trash2 } from 'lucide-react'
import { changeFor } from '@/lib/change'
import { parseMoney, formatMoney as money } from '@/lib/money'
import { InvoiceSheet } from '@/components/invoice-sheet'
import { groupProducts } from '@/lib/categories'
import { SectionIcon } from '@/components/product-thumb'
import { SectionTabs, type SectionFilter } from '@/components/section-tabs'
import { addSessionItem, removeSessionItem, checkout, quoteSale, type ApiSaleQuote, listSessionItems, type ApiSessionItem, getDevices, getProducts, listSessions, newIdempotencyKey, printInvoice, type ApiSaleGaming, type ApiProduct, type ApiSale, type ApiSessionSummary } from '@/lib/ghost-api'


/** Cash POS. The cart total here is a preview: the server recomputes prices, stock and totals at checkout. */
export function StaffPos({ token, shiftId, isAdmin = false, onSold, initialSessionId = null, cashierName }: { cashierName?: string; initialSessionId?: string | null; token: string; shiftId: string | null; isAdmin?: boolean; onSold?: () => void }) {
  const [products, setProducts] = useState<ApiProduct[]>([])
  const [loading, setLoading] = useState(true)
  const [search, setSearch] = useState('')
  const [cart, setCart] = useState<Record<string, number>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [receipt, setReceipt] = useState<ApiSale | null>(null)
  // One key per cart content: a retry after a timeout reuses it, so the server can never charge twice.
  const keyRef = useRef<string>(newIdempotencyKey())
  const [sessionId, setSessionId] = useState(initialSessionId && !initialSessionId.startsWith('run:') ? initialSessionId : '')
  // A running session cannot be invoiced yet, but products can be added to it. They join its invoice when it ends.
  const [runningId, setRunningId] = useState(initialSessionId?.startsWith('run:') ? initialSessionId.slice(4) : '')
  const [runningSessions, setRunningSessions] = useState<ApiSessionSummary[]>([])
  const [itemsRevision, setItemsRevision] = useState(0)
  const [itemBusy, setItemBusy] = useState(false)
  const [doneSessions, setDoneSessions] = useState<ApiSessionSummary[]>([])
  const [received, setReceived] = useState('')
  const [receivedForReceipt, setReceivedForReceipt] = useState('')
  const [customerName, setCustomerName] = useState('')
  const [receiptGaming, setReceiptGaming] = useState<ApiSaleGaming | null>(null)
  const [deviceNames, setDeviceNames] = useState<Record<string, string>>({})
  const [discountType, setDiscountType] = useState<'None' | 'Fixed' | 'Percent'>('None')
  const [discountValue, setDiscountValue] = useState('')
  const [discountReason, setDiscountReason] = useState('')
  const [printing, setPrinting] = useState(false)
  const [sessionItems, setSessionItems] = useState<ApiSessionItem[]>([])
  const itemsSessionId = runningId || sessionId
  useEffect(() => {
    if (!itemsSessionId) return
    let cancelled = false
    listSessionItems(token, itemsSessionId).then((x) => { if (!cancelled) setSessionItems(x) }).catch(() => undefined)
    return () => { cancelled = true }
  }, [token, itemsSessionId, itemsRevision])
  useEffect(() => {
    let cancelled = false
    listSessions(token, { status: 'Active', pageSize: 100 }).then((page) => { if (!cancelled) setRunningSessions(page.items.filter((x) => !x.needsReview && !x.isVoided)) }).catch(() => undefined)
    return () => { cancelled = true }
  }, [token, receipt, itemsRevision])
  const sessionItemsShown = itemsSessionId ? sessionItems : []
  const sessionItemsTotal = sessionItemsShown.reduce((sum, i) => sum + i.lineTotal, 0)

  useEffect(() => {
    if (!shiftId) return
    let cancelled = false
    listSessions(token, { status: 'Completed', shiftId, pageSize: 100 })
      .then((page) => { if (!cancelled) setDoneSessions(page.items.filter((x) => !x.isInvoiced && !x.isVoided)) })
      .catch(() => undefined)
    getDevices(token).then((d) => { if (!cancelled) setDeviceNames(Object.fromEntries(d.map((x) => [x.id, x.name]))) }).catch(() => undefined)
    return () => { cancelled = true }
  }, [token, shiftId, receipt])

  useEffect(() => {
    let cancelled = false
    getProducts(token)
      .then((items) => { if (!cancelled) setProducts(items) })
      .catch((reason: unknown) => { if (!cancelled) setError(reason instanceof Error ? reason.message : 'تعذر تحميل المنتجات.') })
      .finally(() => { if (!cancelled) setLoading(false) })
    return () => { cancelled = true }
  }, [token])

  const byId = useMemo(() => new Map(products.map((p) => [p.id, p])), [products])
  const lines = Object.entries(cart).map(([id, quantity]) => ({ product: byId.get(id)!, quantity })).filter((l) => l.product)
  const total = lines.reduce((sum, l) => sum + l.product.salePrice * l.quantity, 0)
  const discountNumber = parseMoney(discountValue)

  // F2: the real total comes from the server's quote (gaming charge and discount included).
  // The client-side figure above is only a fallback while the quote is loading or unavailable.
  const [quote, setQuote] = useState<ApiSaleQuote | null>(null)
  const [quoteError, setQuoteError] = useState('')
  const cartSignature = `${shiftId ?? ''}|${sessionId}|${lines.map((l) => `${l.product.id}:${l.quantity}`).join(',')}|${discountType}|${discountValue}|${discountReason}`
  useEffect(() => {
    let cancelled = false
    const timer = setTimeout(() => {
      if (!shiftId || (lines.length === 0 && !sessionId)) { if (!cancelled) { setQuote(null); setQuoteError('') } ; return }
      const discount = isAdmin && discountType !== 'None' && Number.isFinite(discountNumber) && discountNumber > 0 && discountReason.trim().length > 0
        ? { type: discountType, value: discountNumber, reason: discountReason.trim() }
        : undefined
      quoteSale(token, { shiftId, items: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity })), ...(sessionId ? { sessionId } : {}), ...(discount ? { discount } : {}) })
        .then((q) => { if (!cancelled) { setQuote(q); setQuoteError('') } })
        .catch((reason: unknown) => { if (!cancelled) { setQuote(null); setQuoteError(reason instanceof Error ? reason.message : '') } })
    }, 400)
    return () => { cancelled = true; clearTimeout(timer) }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [token, cartSignature])
  // What the customer owes right now: the server's number when we have it.
  const dueTotal = quote?.total ?? total + sessionItemsTotal
  const [sectionFilter, setSectionFilter] = useState<SectionFilter>('all')
  const shown = products.filter((p) => !search.trim() || p.name.toLowerCase().includes(search.trim().toLowerCase()) || p.barcode === search.trim())
  const groups = groupProducts(shown, sectionFilter)

  const discountValid = discountType === 'None' || (Number.isFinite(discountNumber) && discountNumber > 0 && (discountType === 'Fixed' || discountNumber <= 100) && discountReason.trim().length > 0)

  // Any change to what is being sold is a different checkout, so it gets a new key. Only a retry of the same checkout reuses it.
  const toNumber = parseMoney
  const shortPay = changeFor(received, dueTotal).kind === 'short'
  function touchCheckout() { keyRef.current = newIdempotencyKey() }

  async function doPrint(saleId: string) {
    setPrinting(true)
    setError('')
    try {
      const result = await printInvoice(token, saleId)
      setReceipt(result.sale)
      setReceiptGaming(result.gaming ?? null)
      setTimeout(() => {
        document.body.classList.add('receipt-printing')
        window.addEventListener('afterprint', () => document.body.classList.remove('receipt-printing'), { once: true })
        window.print()
      }, 50)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر تسجيل الطباعة.')
    } finally {
      setPrinting(false)
    }
  }

  const inCart = (id: string) => runningId ? sessionItems.filter((i) => i.productId === id).reduce((n, i) => n + i.quantity, 0) : (cart[id] ?? 0)
  async function itemAction(action: () => Promise<unknown>) {
    if (itemBusy) return
    setItemBusy(true); setError('')
    try { await action(); setItemsRevision((r) => r + 1); getProducts(token).then(setProducts).catch(() => undefined) }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'تعذر إكمال العملية.') }
    finally { setItemBusy(false) }
  }
  function pickProduct(id: string) { if (runningId) void itemAction(() => addSessionItem(token, runningId, id, 1)); else change(id, 1) }
  function chooseSession(value: string) {
    setReceipt(null); setError(''); setSessionItems([])
    if (value.startsWith('run:')) { setRunningId(value.slice(4)); setSessionId(''); setCart({}) } else { setRunningId(''); setSessionId(value) }
    touchCheckout()
  }
  const deviceOf = (s?: ApiSessionSummary) => (s?.currentDeviceId && deviceNames[s.currentDeviceId]) || 'جلسة'
  const timeOf = (s: ApiSessionSummary) => new Date(s.startedAt).toLocaleTimeString('ar-EG-u-nu-latn', { hour: '2-digit', minute: '2-digit' })

  function change(id: string, delta: number) {
    keyRef.current = newIdempotencyKey() // cart changed: this is a different sale
    setReceipt(null)
    setError('')
    setCart((current) => {
      const next = Math.max((current[id] ?? 0) + delta, 0)
      const copy = { ...current }
      if (next === 0) delete copy[id]; else copy[id] = next
      return copy
    })
  }

  async function pay() {
    if (busy || !shiftId || (lines.length === 0 && !sessionId) || !discountValid) return
    if (shortPay && discountType === 'None' && customerName.trim().length === 0) { setError('اكتب اسم العميل: المبلغ المستلم أقل من الإجمالي وسيُسجَّل الباقي دينًا عليه.'); return }
    setBusy(true)
    setError('')
    try {
      const sale = await checkout(token, { shiftId, items: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity })), idempotencyKey: keyRef.current, ...(received.trim() !== '' && Number.isFinite(toNumber(received)) && toNumber(received) >= 0 ? { amountReceived: toNumber(received) } : {}), ...(shortPay && customerName.trim() ? { customerName: customerName.trim() } : {}), ...(sessionId ? { sessionId } : {}), ...(isAdmin && discountType !== 'None' ? { discount: { type: discountType, value: discountNumber, reason: discountReason.trim() } } : {}) })
      setReceipt(sale)
      setReceivedForReceipt(received)
      setReceived('')
      setCustomerName('')
      if (sessionId) setDoneSessions((list) => list.filter((x) => x.id !== sessionId))
      setCart({})
      setSessionId('')
      setDiscountType('None'); setDiscountValue(''); setDiscountReason('')
      keyRef.current = newIdempotencyKey()
      onSold?.()
      getProducts(token).then(setProducts).catch(() => undefined)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر إتمام البيع. يمكنك المحاولة مرة أخرى دون خطر تكرار الفاتورة.')
    } finally {
      setBusy(false)
    }
  }

  return <div className="inner-page">
    <div className="page-heading compact"><div><p className="eyebrow">الطلبات والمنتجات</p><h1>نقطة البيع</h1><p className="subheading">بيع نقدي. السعر والمخزون والإجمالي يحسبها النظام عند الدفع.</p></div></div>
    {!shiftId && <div className="notice-bar" role="alert"><div className="notice-icon"><CupSoda size={17} /></div><div><strong>لا يوجد شيفت مفتوح</strong><p>افتح شيفتك من شاشة شيفتي قبل البيع.</p></div></div>}
    {error && <div className="notice-bar" role="alert"><div className="notice-icon"><TriangleAlert size={17} /></div><div><strong>تعذر الإكمال</strong><p>{error}</p></div></div>}
    {receipt && <div className="notice-bar" aria-live="polite"><div className="notice-icon"><CupSoda size={17} /></div><div><strong>تم البيع · فاتورة {receipt.invoiceNumber}</strong><p>الإجمالي {money(receipt.total)}{receipt.discountAmount > 0 ? ` · خصم ${money(receipt.discountAmount)}` : ''}</p>{(receipt.debtAmount ?? 0) > 0 && <p data-testid="receipt-debt" role="status">المدفوع {money(receipt.paidTotal)} · المتبقي على العميل: <b>{money(receipt.debtAmount ?? 0)}</b></p>}{(() => { const r = changeFor(receivedForReceipt, receipt.total); return r.kind === 'change' ? <p data-testid="receipt-change">المستلم {money(Number(receivedForReceipt.replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))))} · الباقي للعميل: <b>{money(r.amount)}</b></p> : null })()}<button disabled={printing} onClick={() => void doPrint(receipt.id)}>{printing ? 'جارٍ الطباعة…' : 'طباعة الفاتورة'}</button></div></div>}
    {receipt && <InvoiceSheet sale={receipt} cashierName={cashierName} gaming={receiptGaming} />}
    <div className="pos-layout">
    <div className="pos-products">
    <input className="pos-search" aria-label="بحث عن منتج أو باركود" placeholder="ابحث بالاسم أو الباركود" value={search} onChange={(e) => setSearch(e.target.value)} onKeyDown={(e) => { if (e.key !== 'Enter') return; e.preventDefault(); const q = search.trim(); if (!q) return; const exact = products.filter((p) => p.barcode === q); const pick = exact.length === 1 ? exact[0] : shown.length === 1 ? shown[0] : null; if (pick && shiftId && !(pick.trackStock && pick.stockQuantity <= inCart(pick.id))) { pickProduct(pick.id); setSearch('') } }} />
    {loading && <p aria-live="polite">جاري تحميل المنتجات…</p>}
    {!loading && shown.length === 0 && <p className="ov-empty">لا توجد منتجات مطابقة.</p>}
    <SectionTabs products={products} value={sectionFilter} onChange={setSectionFilter} />
    {groups.map((g) => <section key={g.id} className="pos-section" aria-label={g.label}>
      <h2 className="pos-section-title"><SectionIcon id={g.id} size={17} />{g.label}</h2>
      {g.categories.map((c) => <div key={c.name} className="pos-category">
        {g.categories.length > 1 && <h3>{c.name}</h3>}
        <div className="pos-grid">{c.items.map((p) => {
      const out = p.trackStock && p.stockQuantity <= inCart(p.id)
      const reason = !shiftId ? 'افتح شيفتك أولًا' : out ? (inCart(p.id) > 0 ? (runningId ? 'كل المتاح أضيف للجلسة' : 'كل المتاح في السلة') : 'نفد المخزون') : ''
      return <button key={p.id} className={`pos-card ${out ? 'is-out' : ''}`} disabled={!shiftId || out || itemBusy} title={reason || undefined} onClick={() => pickProduct(p.id)}>
        <span className="pos-name">{p.name}</span>
        <span className="pos-foot"><strong>{money(p.salePrice)}</strong>{p.trackStock && <small className={`pos-stock ${p.stockQuantity <= 0 ? 'is-zero' : ''}`}>{p.stockQuantity <= 0 ? 'نفد المخزون' : `متاح ${p.stockQuantity}`}</small>}</span>
        {out && <small className="pos-reason">{reason}</small>}
      </button>
        })}</div>
      </div>)}
    </section>)}
    </div>
    <section className="panel pos-cart" aria-label="سلة البيع">
      <div className="panel-heading"><div><h2>السلة</h2></div>{lines.length > 0 && <button type="button" className="link-button" onClick={() => { setCart({}); touchCheckout() }}>تفريغ السلة</button>}</div>
      {runningId && <div className="notice-bar" data-testid="running-session-note"><div><strong>تضيف الآن إلى جلسة جارية</strong><p>كل منتج تضغط عليه يُسجَّل في الجلسة فورًا. يُحاسَب مع وقت اللعب في فاتورة واحدة بعد إنهاء الجلسة من صفحة الأجهزة.</p></div></div>}
      {runningId && sessionItems.length === 0 && <p className="ov-empty">لم تُضف منتجات لهذه الجلسة بعد.</p>}
      {runningId && sessionItems.map((i) => <div key={i.id} className="pos-line" data-testid="running-item-row"><span className="pos-line-name">{i.productName}<small>{money(i.unitPrice)} × {i.quantity}</small></span><span className="pos-line-total">{money(i.lineTotal)}</span><button aria-label="حذف" className="pos-del" disabled={itemBusy} onClick={() => itemAction(() => removeSessionItem(token, runningId, i.id))}><Trash2 size={14} /></button></div>)}
      {!runningId && lines.length === 0 && <p className="ov-empty">السلة فارغة. اضغط على منتج لإضافته.</p>}
      {lines.map((l) => <div key={l.product.id} className="pos-line"><span className="pos-line-name">{l.product.name}<small>{money(l.product.salePrice)}</small></span>
        <span className="pos-qty"><button aria-label="إنقاص" onClick={() => change(l.product.id, -1)}><Minus size={14} /></button><b>{l.quantity}</b><button aria-label="زيادة" disabled={l.product.trackStock && l.quantity >= l.product.stockQuantity} onClick={() => change(l.product.id, 1)}><Plus size={14} /></button></span>
        <span className="pos-line-total">{money(l.product.salePrice * l.quantity)}</span>
        <button aria-label="حذف" className="pos-del" onClick={() => change(l.product.id, -l.quantity)}><Trash2 size={14} /></button></div>)}
      {!runningId && sessionItemsShown.length > 0 && <div className="pos-session-items"><h3>{`أضيف أثناء الجلسة${(() => { const d = doneSessions.find((x) => x.id === sessionId); const n = d?.currentDeviceId ? deviceNames[d.currentDeviceId] : ''; return n ? ` · ${n}` : '' })()}`}</h3>{Object.values(sessionItemsShown.reduce<Record<string, { key: string; productName: string; unitPrice: number; quantity: number; lineTotal: number }>>((acc, i) => { const key = `${i.productId}|${i.unitPrice}`; const g = acc[key] ?? (acc[key] = { key, productName: i.productName, unitPrice: i.unitPrice, quantity: 0, lineTotal: 0 }); g.quantity += i.quantity; g.lineTotal += i.lineTotal; return acc }, {})).map((g) => <div key={g.key} className="pos-line"><span className="pos-line-name">{g.productName}<small>{money(g.unitPrice)} × {g.quantity}</small></span><span /><span className="pos-line-total">{money(g.lineTotal)}</span><span /></div>)}<p className="ov-empty">تُضاف تلقائيًا إلى الفاتورة.</p></div>}
      <label className="pos-session">ربط بجلسة منتهية أو جارية (اختياري)
        <select value={runningId ? `run:${runningId}` : sessionId} onChange={(e) => chooseSession(e.target.value)}>
          <option value="">بدون جلسة (بيع مباشر)</option>
          {doneSessions.length > 0 && <optgroup label="جلسات منتهية: فاتورة ودفع">{doneSessions.map((s) => <option key={s.id} value={s.id}>{deviceOf(s)} · بدأت {timeOf(s)}</option>)}</optgroup>}
          {runningSessions.length > 0 && <optgroup label="جلسات جارية: إضافة منتجات للجلسة">{runningSessions.map((s) => <option key={s.id} value={`run:${s.id}`}>{deviceOf(s)} · بدأت {timeOf(s)}</option>)}</optgroup>}
        </select></label>
      {runningId && sessionItems.length > 0 && <p className="pos-total"><span>إجمالي منتجات الجلسة</span><b>{money(sessionItemsTotal)}</b></p>}
      {!runningId && <>
      {isAdmin && <div className="form-grid">
        <label>الخصم (أدمن فقط)<select value={discountType} onChange={(e) => { setDiscountType(e.target.value as 'None' | 'Fixed' | 'Percent'); touchCheckout() }}><option value="None">بدون</option><option value="Fixed">مبلغ ثابت</option><option value="Percent">نسبة %</option></select></label>
        {discountType !== 'None' && <><label>القيمة<input inputMode="decimal" value={discountValue} onChange={(e) => { setDiscountValue(e.target.value); touchCheckout() }} /></label>
        <label>السبب (مطلوب)<input value={discountReason} onChange={(e) => { setDiscountReason(e.target.value); touchCheckout() }} /></label></>}
      </div>}
      {quote ? <p className="pos-total" data-testid="pos-server-total"><span>الإجمالي (من السيرفر)</span><b>{money(quote.total)}</b></p>
        : <p className="pos-total"><span>الإجمالي المبدئي</span><b>{money(total + sessionItemsTotal)}</b></p>}
      {quote && (quote.gamingAmount ?? 0) > 0 && <p className="ov-empty">يشمل وقت اللعب {money(quote.gamingAmount ?? 0)}.</p>}
      {quote && quote.discountAmount > 0 && <p className="ov-empty">بعد خصم {money(quote.discountAmount)}.</p>}
      {quoteError && <p role="alert" className="admin-login-error">{quoteError}</p>}
      {quote && quote.warnings.length > 0 && <p role="alert" className="admin-login-error">{quote.warnings.join(' ')}</p>}
      <div className="pos-change" data-testid="pos-change">
        <label>المبلغ المستلم من العميل (ج.م)<input inputMode="decimal" dir="ltr" value={received} onChange={(e) => { setReceived(e.target.value); touchCheckout() }} placeholder="مثال: 200" /></label>
        {(() => { const r = changeFor(received, dueTotal); return r.kind === 'change' ? <p data-testid="pos-change-result">الباقي للعميل: <b>{money(r.amount)}</b></p> : r.kind === 'short' ? <p data-testid="pos-change-result" role="status">المتبقي على العميل: <b>{money(r.amount)}</b></p> : null })()}
        {shortPay && <label>{discountType === 'None' ? 'اسم العميل (مطلوب لتسجيل الباقي دينًا)' : 'اسم العميل (يُطلب إن بقي جزء من الفاتورة بعد الخصم)'}<input data-testid="pos-customer-name" value={customerName} maxLength={100} onChange={(e) => { setCustomerName(e.target.value); touchCheckout() }} /></label>}
        {sessionId && !quote && <small>هذا المبلغ المبدئي لا يشمل وقت اللعب. الإجمالي النهائي يظهر بعد تأكيد البيع.</small>}
      </div>
      <button className="primary-button" disabled={busy || !shiftId || (lines.length === 0 && !sessionId) || !discountValid} onClick={pay}>{busy ? 'جارٍ الدفع…' : 'تأكيد البيع نقدًا'}</button>
      </>}
    </section>
    </div>
  </div>
}
