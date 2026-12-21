'use client'

import { useEffect, useMemo, useRef, useState } from 'react'
import { ChevronLeft, CupSoda, TriangleAlert, Minus, Plus, Trash2 } from 'lucide-react'
import { changeFor } from '@/lib/change'
import { applyReceiptPageSize } from '@/lib/print-page'
import { posShortcut } from '@/lib/pos-shortcuts'
import { parseMoney, formatMoney as money } from '@/lib/money'
import { sumMoney } from '@/lib/money-sum'
import { cartLineView, findPriceDrift } from '@/lib/price-check'
import { Alert } from '@/components/ui/alert'
import { CustomerPicker } from '@/components/customer-picker'
import type { Customer } from '@/lib/api-v2'
import { InvoiceSheet } from '@/components/invoice-sheet'
import { IconByKey } from '@/components/product-thumb'
import { DEFAULT_CATEGORIES, tileKeyOf } from '@/lib/tiles'
import { getCategories, type ApiCategory } from '@/lib/api-v2'
import { PosCategoryTiles } from '@/components/pos-category-tiles'
import { ProductCardSheet } from '@/components/product-card-sheet'
import { cartFingerprint, checkoutKeyFor, clearCheckoutKey, touchCheckoutKey } from '@/lib/checkout-key'
import { confirmBlockedReason } from '@/lib/confirm-gate'
import { addSessionItem, removeSessionItem, checkout, quoteSale, getDiscountPolicy, type ApiSaleQuote, listSessionItems, type ApiSessionItem, getDevices, getProducts, listSessions, newIdempotencyKey, printInvoice, type ApiSaleGaming, type ApiProduct, type ApiSale, type ApiSessionSummary, listCarriedDrinks, type ApiCarriedDrink } from '@/lib/ghost-api'
import { formatClock, VENUE_TZ } from '@/lib/dates'
import { debtAmountKey } from '@/lib/pos-debt'
import { liveQuoteScope } from '@/lib/live-quote'
import styles from '@/components/staff-pos.module.css'


/** Cash POS. The cart total here is a preview: the server recomputes prices, stock and totals at checkout. */
export function StaffPos({ token, shiftId, isAdmin = false, onSold, initialSessionId = null, onSessionConsumed, cashierName }: { cashierName?: string; initialSessionId?: string | null; onSessionConsumed?: () => void; token: string; shiftId: string | null; isAdmin?: boolean; onSold?: () => void }) {
  const [products, setProducts] = useState<ApiProduct[]>([])
  // The staff card sheet: what goes into a serving and how it is made. Read-only, never a sale.
  const [cardFor, setCardFor] = useState<ApiProduct | null>(null)
  // Live amount of the running session: the server's quote (time so far + the items added), refreshed on a timer. It is
  // stored with the session and shift it was fetched for, so a quote fetched for another session is never on screen, not
  // even in the render where the cashier switches sessions (owner, 21 Dec 2026).
  const [liveQuoteFor, setLiveQuoteFor] = useState<{ sessionId: string; shiftId: string; quote: ApiSaleQuote | null; failed: boolean } | null>(null)
  const [loading, setLoading] = useState(true)
  const [search, setSearch] = useState('')
  const [cart, setCart] = useState<Record<string, number>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [priceNotice, setPriceNotice] = useState('')
  const [receipt, setReceipt] = useState<ApiSale | null>(null)
  // Set when a sale's server numbers differ from the preview; full = invoice total compared (plain cash sale), otherwise product portion only.
  const [mismatch, setMismatch] = useState<{ id: string; full: boolean } | null>(null)
  // Last-known product names, kept so a line whose product became unavailable can still be shown by name.
  const [knownNames, setKnownNames] = useState<Record<string, string>>({})
  // One key per cart content: a retry after a timeout reuses it, so the server can never charge twice.
  const keyRef = useRef<string>(newIdempotencyKey())
  const [sessionId, setSessionId] = useState(initialSessionId && !initialSessionId.startsWith('run:') ? initialSessionId : '')
  // The dashboard hands the session over once (reviewer #2, 4 Dec 2026). Leaving it set made the POS come back with an
  // already-invoiced session and a live confirm button.
  useEffect(() => { if (initialSessionId) onSessionConsumed?.() }, [initialSessionId, onSessionConsumed])
  const [billedSessions, setBilledSessions] = useState<string[]>([])
  // A running session cannot be invoiced yet, but products can be added to it. They join its invoice when it ends.
  const [runningId, setRunningId] = useState(initialSessionId?.startsWith('run:') ? initialSessionId.slice(4) : '')
  const [runningSessions, setRunningSessions] = useState<ApiSessionSummary[]>([])
  const [itemsRevision, setItemsRevision] = useState(0)
  const [itemBusy, setItemBusy] = useState(false)
  const [itemsError, setItemsError] = useState(false)
  const cartRef = useRef<HTMLElement | null>(null)
  const searchRef = useRef<HTMLInputElement | null>(null)
  const confirmRef = useRef<HTMLButtonElement | null>(null)
  const linesRef = useRef<HTMLDivElement | null>(null)
  const [cartOverflow, setCartOverflow] = useState(false)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const action = posShortcut(e, document.querySelector('[aria-modal="true"], dialog[open]') !== null)
      if (!action) return
      if (action === 'search') { e.preventDefault(); searchRef.current?.focus(); searchRef.current?.select() }
      else if (action === 'confirm') { e.preventDefault(); if (confirmRef.current && !confirmRef.current.disabled) { confirmRef.current.scrollIntoView({ block: 'nearest' }); confirmRef.current.focus() } }
      else if (document.activeElement === searchRef.current) { setSearch(''); searchRef.current?.blur() }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])
  const [cartInView, setCartInView] = useState(false)
  useEffect(() => {
    const el = cartRef.current
    if (!el || typeof IntersectionObserver === 'undefined') return
    const io = new IntersectionObserver(([entry]) => setCartInView(entry.isIntersecting), { threshold: 0.15 })
    io.observe(el)
    return () => io.disconnect()
  }, [])
  const [doneSessions, setDoneSessions] = useState<ApiSessionSummary[]>([])
  const [received, setReceived] = useState('')
  const [receivedForReceipt, setReceivedForReceipt] = useState('')
  const [customer, setCustomer] = useState<Customer | null>(null)
  const [special, setSpecial] = useState(false)
  const [allowDebt, setAllowDebt] = useState(false)
  // The amounts the debt tick was given for. Kept beside allowDebt so the reset happens during render (see below).
  const [debtFor, setDebtFor] = useState('')
  const [receiptGaming, setReceiptGaming] = useState<ApiSaleGaming | null>(null)
  const [deviceNames, setDeviceNames] = useState<Record<string, string>>({})
  const [discountType, setDiscountType] = useState<'None' | 'Fixed' | 'Percent'>('None')
  const [discountValue, setDiscountValue] = useState('')
  const [discountReason, setDiscountReason] = useState('')
  // Staff may discount only when an Admin turned it on in Settings; the server enforces the same rule and the cap.
  const [staffDiscountAllowed, setStaffDiscountAllowed] = useState(false)
  const [discountCap, setDiscountCap] = useState<{ products: number; gaming: number } | null>(null)
  const [printing, setPrinting] = useState(false)
  const [sessionItems, setSessionItems] = useState<ApiSessionItem[]>([])
  // The drinks a cancelled session kept (owner, 6 Dec 2026): listed here, charged here, and only then do they leave stock.
  const [carried, setCarried] = useState<ApiCarriedDrink[]>([])
  const [carriedError, setCarriedError] = useState(false)
  // A session list that failed to load used to be swallowed, and the dropdown quietly showed "بدون جلسة" only
  // (reviewer #2, 4 Dec 2026). Now it says so and offers a retry.
  const [sessionsError, setSessionsError] = useState(false)
  const [sessionsRetry, setSessionsRetry] = useState(0)
  const itemsSessionId = runningId || sessionId
  useEffect(() => {
    if (!itemsSessionId) return
    let cancelled = false
    listSessionItems(token, itemsSessionId).then((x) => { if (!cancelled) { setSessionItems(x); setItemsError(false) } }).catch(() => { if (!cancelled) setItemsError(true) })
    return () => { cancelled = true }
  }, [token, itemsSessionId, itemsRevision])
  useEffect(() => {
    let cancelled = false
    listSessions(token, { status: 'Active', pageSize: 100 })
      .then((page) => { if (!cancelled) { setRunningSessions(page.items.filter((x) => !x.needsReview && !x.isVoided)); setSessionsError(false) } })
      .catch(() => { if (!cancelled) setSessionsError(true) })
    return () => { cancelled = true }
  }, [token, receipt, itemsRevision, sessionsRetry])
  const sessionItemsShown = itemsSessionId ? sessionItems : []
  const sessionItemsTotal = sumMoney(sessionItemsShown.map((i) => i.lineTotal))

  useEffect(() => {
    if (!shiftId) return
    let cancelled = false
    listSessions(token, { status: 'Completed', shiftId, pageSize: 100 })
      .then((page) => { if (!cancelled) { setDoneSessions(page.items.filter((x) => !x.isInvoiced && !x.isVoided)); setSessionsError(false) } })
      .catch(() => { if (!cancelled) setSessionsError(true) })
    getDevices(token).then((d) => { if (!cancelled) setDeviceNames(Object.fromEntries(d.map((x) => [x.id, x.name]))) }).catch(() => undefined)
    listCarriedDrinks(token)
      .then((rows) => { if (!cancelled) { setCarried(rows); setCarriedError(false) } })
      .catch(() => { if (!cancelled) setCarriedError(true) })
    return () => { cancelled = true }
  }, [token, shiftId, receipt, sessionsRetry])

  useEffect(() => {
    let cancelled = false
    getProducts(token, undefined, true)
      .then((items) => { if (!cancelled) { setKnownNames((current) => ({ ...current, ...Object.fromEntries(items.map((p) => [p.id, p.name])) })); setProducts(items) } })
      .catch((reason: unknown) => { if (!cancelled) setError(reason instanceof Error ? reason.message : 'تعذر تحميل المنتجات.') })
      .finally(() => { if (!cancelled) setLoading(false) })
    return () => { cancelled = true }
  }, [token])

  useEffect(() => {
    let cancelled = false
    getDiscountPolicy(token)
      .then((p) => { if (!cancelled) { setStaffDiscountAllowed(p.staffDiscountAllowed); setDiscountCap({ products: p.maxProductPercent, gaming: p.maxGamingPercent }) } })
      .catch(() => undefined)
    return () => { cancelled = true }
  }, [token])
  const canDiscount = isAdmin || staffDiscountAllowed

  const byId = useMemo(() => new Map(products.map((p) => [p.id, p])), [products])
  const lines = Object.entries(cart).map(([id, quantity]) => ({ product: byId.get(id)!, quantity })).filter((l) => l.product)
  // Cart ids whose product is no longer in the active list: shown explicitly and must be removed before selling.
  const missingIds = Object.keys(cart).filter((id) => !byId.has(id))
  const total = sumMoney(lines.map((l) => l.product.salePrice * l.quantity))
  const discountNumber = parseMoney(discountValue)
  // F2: the real total comes from the server's quote (gaming charge and discount included).
  // The client-side figure above is only a fallback while the quote is loading or unavailable.
  const [quote, setQuote] = useState<ApiSaleQuote | null>(null)
  const [quoteError, setQuoteError] = useState('')
  const [quoteRetry, setQuoteRetry] = useState(0)
  const cartSignature = `${shiftId ?? ''}|${sessionId}|${lines.map((l) => `${l.product.id}:${l.quantity}`).join(',')}|${discountType}|${discountValue}|${discountReason}|${special}`
  useEffect(() => {
    let cancelled = false
    const timer = setTimeout(() => {
      if (!shiftId || (lines.length === 0 && !sessionId)) { if (!cancelled) { setQuote(null); setQuoteError('') } ; return }
      const discount = canDiscount && discountType !== 'None' && Number.isFinite(discountNumber) && discountNumber > 0 && discountReason.trim().length > 0
        ? { type: discountType, value: discountNumber, reason: discountReason.trim() }
        : undefined
      quoteSale(token, { shiftId, items: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity })), ...(sessionId ? { sessionId } : {}), ...(discount ? { discount } : {}), ...(special ? { specialPrice: true } : {}) })
        .then((q) => { if (!cancelled) { setQuote(q); setQuoteError('') } })
        .catch((reason: unknown) => { if (!cancelled) { setQuote(null); setQuoteError(reason instanceof Error ? reason.message : '') } })
    }, 400)
    return () => { cancelled = true; clearTimeout(timer) }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [token, cartSignature, quoteRetry])
  // The key this sale is billed with lives in sessionStorage, bound to what is being sold (reviewer #2, 4 Dec 2026).
  // A reload after a lost response therefore retries with the key the server already saw, and a changed sale gets a new one.
  const saleFingerprint = cartFingerprint({
    items: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity })),
    sessionId,
    customerId: customer?.id ?? null,
    special,
    discount: canDiscount && discountType !== 'None' && Number.isFinite(discountNumber) && discountNumber > 0 && discountReason.trim().length > 0
      ? { type: discountType, value: discountNumber, reason: discountReason.trim() }
      : null,
  })
  useEffect(() => {
    const storage = typeof window !== 'undefined' ? window.sessionStorage : null
    keyRef.current = checkoutKeyFor(storage, saleFingerprint, newIdempotencyKey)
  }, [saleFingerprint])
  // What the customer is asked to pay: the server's number when we have it; else cart lines plus session items summed in piasters.
  const dueTotal = quote?.total ?? sumMoney([total, sessionItemsTotal])
  const [tile, setTile] = useState<string | null>(null)
  const [categories, setCategories] = useState<ApiCategory[]>(DEFAULT_CATEGORIES)
  useEffect(() => { let off = false; getCategories(token).then((c) => { if (!off && c.length > 0) setCategories(c) }).catch(() => undefined); return () => { off = true } }, [token])
  const sellable = products.filter((p) => !p.isIngredient)
  const shown = sellable.filter((p) => !search.trim() || p.name.toLowerCase().includes(search.trim().toLowerCase()) || p.barcode === search.trim())
  // A search looks across every category; otherwise only the tapped tile's products show.
  const searching = search.trim() !== ''
  const gridItems = (searching || tile !== null ? shown.filter((p) => searching || tileKeyOf(categories, p.category, p.name) === tile) : []).slice().sort((a, b) => a.name.localeCompare(b.name, 'ar'))
  const iconOf = (p: ApiProduct) => { const k = tileKeyOf(categories, p.category, p.name); return categories.find((c) => c.id === k)?.iconKey ?? 'package' }

  const discountValid = discountType === 'None' || (Number.isFinite(discountNumber) && discountNumber > 0 && (discountType === 'Fixed' || discountNumber <= 100) && discountReason.trim().length > 0)

  // Any change to what is being sold is a different checkout, so it gets a new key. Only a retry of the same checkout reuses it.
  const toNumber = parseMoney
  const shortPay = changeFor(received, dueTotal).kind === 'short'
  // Confirm is unavailable while the server's total for this sale is missing or failed (reviewer #2, 4 Dec 2026): a
  // products-only fallback is not the amount the customer owes once play time or a discount is part of the sale.
  const confirmReason = confirmBlockedReason({
    hasShift: !!shiftId, hasLines: lines.length > 0 || !!sessionId, discountValid, shortPay, allowDebt,
    quoteReady: !!quote, quoteFailed: quoteError !== '',
    sessionAlreadyBilled: !!sessionId && billedSessions.includes(sessionId),
  })
  // The key follows the sale, not the click (reviewer #2, 4 Dec 2026): it is rotated by the fingerprint effect above.
  function touchCheckout() { setReceipt(null); setError('') }
  // The debt choice is explicit and only holds for the amounts on screen: any change of received amount or total clears it.
  // This is React's own adjust-during-render reset rather than an effect, so the tick is gone in the same render that
  // changed the amount and is never on screen against numbers it was not given for (owner, 21 Dec 2026).
  const debtKey = debtAmountKey(received, dueTotal)
  if (debtFor !== debtKey) {
    setDebtFor(debtKey)
    setAllowDebt(false)
  }

  async function doPrint(saleId: string) {
    setPrinting(true)
    setError('')
    try {
      const result = await printInvoice(token, saleId)
      setReceipt(result.sale)
      setReceiptGaming(result.gaming ?? null)
      setTimeout(() => {
        document.body.classList.add('receipt-printing')
        // The slip is an 80mm roll, not an A4 page: the page size is swapped only for this print.
        const restorePageSize = applyReceiptPageSize()
        window.addEventListener('afterprint', () => { document.body.classList.remove('receipt-printing'); restorePageSize() }, { once: true })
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
    try { await action(); setItemsRevision((r) => r + 1); getProducts(token, undefined, true).then((items) => { setKnownNames((current) => ({ ...current, ...Object.fromEntries(items.map((p) => [p.id, p.name])) })); setProducts(items) }).catch(() => undefined) }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'تعذر إكمال العملية.') }
    finally { setItemBusy(false) }
  }
  // While products are being added to a running session, show what that session costs right now. The number is the
  // server's quote (gaming time so far plus the session's items), never a figure computed here, and it is only a
  // preview: the invoice is made when the session ends.
  const liveQuoteShown = liveQuoteFor && liveQuoteFor.sessionId === runningId && liveQuoteFor.shiftId === shiftId ? liveQuoteFor : null
  const liveQuote = liveQuoteShown?.quote ?? null
  const liveQuoteError = liveQuoteShown?.failed ?? false
  useEffect(() => {
    // Nothing to quote with no running session or no open shift: the panel shows the session's own products total
    // (lib/live-quote.ts). The quote itself is read through the session it belongs to, so no stale total has to be cleared.
    const scope = liveQuoteScope(runningId, shiftId)
    if (!scope.load) return
    let live = true
    let timer: ReturnType<typeof setInterval> | null = null
    const load = () => {
      quoteSale(token, { shiftId: scope.shiftId, items: [], sessionId: scope.sessionId })
        .then((q) => { if (live) setLiveQuoteFor({ sessionId: scope.sessionId, shiftId: scope.shiftId, quote: q, failed: false }) })
        .catch(() => { if (live) setLiveQuoteFor((current) => current && current.sessionId === scope.sessionId && current.shiftId === scope.shiftId ? { ...current, failed: true } : { sessionId: scope.sessionId, shiftId: scope.shiftId, quote: null, failed: true }) })
    }
    load()
    timer = setInterval(load, 30000)
    return () => { live = false; if (timer) clearInterval(timer) }
  }, [runningId, shiftId, token, itemsRevision])

  function pickProduct(id: string) { if (busy) return; if (runningId) void itemAction(() => addSessionItem(token, runningId, id, 1)); else change(id, 1) }
  function chooseSession(value: string) {
    if (busy) return
    setReceipt(null); setError(''); setSessionItems([])
    if (value.startsWith('run:')) { setRunningId(value.slice(4)); setSessionId(''); setCart({}) } else { setRunningId(''); setSessionId(value) }
    touchCheckout()
  }
  const deviceOf = (s?: ApiSessionSummary) => (s?.currentDeviceId && deviceNames[s.currentDeviceId]) || 'جلسة'
  const timeOf = (s: ApiSessionSummary) => formatClock(s.startedAt, VENUE_TZ)

  function change(id: string, delta: number) {
    if (busy) return
    setReceipt(null)
    setError('')
    setPriceNotice('')
    setCart((current) => {
      const next = Math.max((current[id] ?? 0) + delta, 0)
      const copy = { ...current }
      if (next === 0) delete copy[id]; else copy[id] = next
      return copy
    })
  }

  // A carried drink is settled by the invoice only when the invoice actually carries it: the cart holds at least its
  // quantity of that product. Two rows of the same drink are allocated in order, so one cart line settles one row.
  const carriedInCart = (() => {
    const taken: Record<string, number> = {}
    const picked: ApiCarriedDrink[] = []
    for (const row of carried) {
      const left = (cart[row.productId] ?? 0) - (taken[row.productId] ?? 0)
      if (!row.isSellable || left < row.quantity) continue
      taken[row.productId] = (taken[row.productId] ?? 0) + row.quantity
      picked.push(row)
    }
    return picked
  })()
  const carriedWaiting = carried.filter((row) => row.isSellable && !carriedInCart.some((picked) => picked.itemId === row.itemId))

  function addCarriedToCart() {
    if (busy || carriedWaiting.length === 0) return
    setReceipt(null); setError(''); setPriceNotice('')
    setCart((current) => {
      const copy = { ...current }
      for (const row of carriedWaiting) copy[row.productId] = (copy[row.productId] ?? 0) + row.quantity
      return copy
    })
    touchCheckout()
  }

  async function pay() {
    if (busy || !shiftId || (lines.length === 0 && !sessionId) || !discountValid) return
    if (!quote) { setError('انتظر حتى يظهر الإجمالي المستحق من النظام. لا يمكن تأكيد البيع بمبلغ محسوب على الشاشة فقط.'); return }
    if (missingIds.length > 0) { setError(`لم يعد متاحًا للبيع: ${missingIds.map((id) => knownNames[id] ?? 'منتج').join('، ')}. احذفه من السلة قبل تأكيد البيع.`); return }
    if (shortPay && discountType === 'None' && !customer) { setError('اختر العميل من القائمة أو أضفه: المبلغ المستلم أقل من الإجمالي وسيُسجَّل الباقي دينًا عليه.'); return }
    if (special && !customer) { setError('السعر الخاص يحتاج اسم المستفيد: اختر العميل أو أضفه.'); return }
    setBusy(true)
    setError('')
    setPriceNotice('')
    try {
      // Money check before committing: reload the price list and refuse to bill stale prices silently.
      // Like with like: a plain cash sale compares the full invoice total the cashier saw; anything with
      // gaming time or a discount compares the products portion only (cart lines plus the session's own
      // items, no gaming charge, no discount), because the server's full total carries all three.
      const plainSale = !sessionId && discountType === 'None'
      const previewFull = dueTotal
      const previewProducts = sumMoney([total, sessionItemsTotal])
      let fresh: ApiProduct[]
      try { fresh = await getProducts(token, undefined, true) } catch { setError('تعذر التأكد من الأسعار الحالية قبل البيع. حاول مرة أخرى.'); return }
      setKnownNames((current) => ({ ...current, ...Object.fromEntries(fresh.map((p) => [p.id, p.name])) }))
      const drift = findPriceDrift(lines.map((l) => ({ id: l.product.id, name: l.product.name, salePrice: l.product.salePrice })), fresh)
      if (drift.missing.length > 0 || drift.changed.length > 0) {
        setProducts(fresh)
        setPriceNotice(drift.missing.length > 0
          ? `لم يعد متاحًا للبيع: ${drift.missing.join('، ')}. احذفه من السلة ثم أعد المحاولة.`
          : `تغيّر سعر: ${drift.changed.join('، ')}. راجع السلة ثم اضغط تأكيد البيع مرة أخرى لإتمام البيع بالأسعار الجديدة.`)
        return
      }
      // The key's five minutes run from the send, not from when the cart was built (reviewer #2, 4 Dec 2026, P3).
      touchCheckoutKey(typeof window !== 'undefined' ? window.sessionStorage : null, saleFingerprint)
      const sale = await checkout(token, { shiftId, items: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity })), idempotencyKey: keyRef.current, ...(received.trim() !== '' && Number.isFinite(toNumber(received)) && toNumber(received) >= 0 ? { amountReceived: toNumber(received) } : {}), ...(customer ? { customerId: customer.id } : {}), ...(special ? { specialPrice: true } : {}), ...(shortPay && allowDebt ? { allowDebt: true } : {}), ...(sessionId ? { sessionId } : {}), ...(!sessionId && carriedInCart.length > 0 ? { carriedItemIds: carriedInCart.map((row) => row.itemId) } : {}), ...(canDiscount && discountType !== 'None' ? { discount: { type: discountType, value: discountNumber, reason: discountReason.trim() } } : {}) })
      setReceipt(sale)
      // Flag any difference between the preview and the server: full invoice total for a plain cash
      // sale; product portion (gaming time and discount excluded from both sides) otherwise.
      const serverProducts = sumMoney(sale.items.filter((i) => i.itemType !== 'Gaming').map((i) => i.lineTotal))
      const differs = special ? false : plainSale ? sale.total !== previewFull : serverProducts !== previewProducts
      setMismatch(differs ? { id: sale.id, full: plainSale } : null)
      setReceivedForReceipt(received)
      setReceived('')
      setCustomer(null); setSpecial(false)
      if (sessionId) { setDoneSessions((list) => list.filter((x) => x.id !== sessionId)); setBilledSessions((list) => [...list, sessionId]) }
      setCart({})
      setSessionId('')
      setDiscountType('None'); setDiscountValue(''); setDiscountReason('')
      clearCheckoutKey(typeof window !== 'undefined' ? window.sessionStorage : null)
      keyRef.current = newIdempotencyKey()
      onSold?.()
      getProducts(token, undefined, true).then((items) => { setKnownNames((current) => ({ ...current, ...Object.fromEntries(items.map((p) => [p.id, p.name])) })); setProducts(items) }).catch(() => undefined)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر إتمام البيع. يمكنك المحاولة مرة أخرى دون خطر تكرار الفاتورة.')
    } finally {
      setBusy(false)
    }
  }

  // Ten items scroll inside the cart, and on a touch till there is no scrollbar to say so: the last visible line fades
  // out while there is more below it, and the fade goes when the list reaches its end.
  useEffect(() => {
    const el = linesRef.current
    if (!el) return
    let timer = 0
    // The fade is as long as the visible part of the row that is cut at the bottom edge, so it ends where that row
    // does and no whole row is dimmed. Measured on mount, on resize and once the scrolling stops, not per frame.
    const measure = () => {
      const box = el.getBoundingClientRect()
      let len = 0
      for (const row of Array.from(el.querySelectorAll<HTMLElement>('.pos-line'))) {
        const b = row.getBoundingClientRect()
        if (b.bottom > box.bottom + 1) { len = Math.round(Math.min(box.bottom - b.top, b.height)); break }
      }
      // Capped at 24px: a row that is 95% visible must not wash out, and the cap is still shorter than any row, so a
      // whole row is never dimmed.
      el.style.setProperty('--fade-len', `${Math.max(0, Math.min(len, 24))}px`)
      setCartOverflow(len > 0)
    }
    const onScroll = () => { window.clearTimeout(timer); timer = window.setTimeout(measure, 120) }
    measure()
    el.addEventListener('scroll', onScroll, { passive: true })
    window.addEventListener('resize', measure)
    return () => { window.clearTimeout(timer); el.removeEventListener('scroll', onScroll); window.removeEventListener('resize', measure) }
  }, [lines.length, runningId, sessionItems.length])

  return <div className={`inner-page pos-page ${styles.screen}`}>
    <div className="page-heading compact"><div><p className="eyebrow">الطلبات والمنتجات</p><h1>نقطة البيع</h1><p className="subheading">بيع نقدي. السعر والمخزون والإجمالي يحسبها النظام عند الدفع.</p></div></div>
    {!shiftId && <div className="notice-bar" role="alert"><div className="notice-icon"><CupSoda size={17} /></div><div><strong>لا يوجد شيفت مفتوح</strong><p>افتح شيفتك من شاشة شيفتي قبل البيع.</p></div></div>}
    {error && <div className="notice-bar notice-bar--error" role="alert"><div className="notice-icon"><TriangleAlert size={17} /></div><div><strong>تعذر الإكمال</strong><p>{error}</p></div></div>}
    {priceNotice && <Alert variant="warning" className="pos-price-notice"><div><strong>راجع تغييرات السلة</strong><p>{priceNotice}</p></div></Alert>}
    {receipt && <div className="notice-bar" aria-live="polite"><div className="notice-icon"><CupSoda size={17} /></div><div><strong>تم البيع · فاتورة {receipt.invoiceNumber}</strong><p>الإجمالي {money(receipt.total)}{receipt.discountAmount > 0 ? ` · خصم ${money(receipt.discountAmount)}` : ''}</p>{mismatch?.id === receipt.id && <p data-testid="receipt-total-mismatch" role="status">{mismatch.full ? 'تنبيه: إجمالي الفاتورة من النظام يختلف عن الإجمالي المعروض قبل الدفع. المبلغ المعتمد هو إجمالي الفاتورة أعلاه.' : 'تنبيه: تغيّر إجمالي المنتجات عن المعروض قبل الدفع. المقارنة على المنتجات فقط، ولا تشمل وقت اللعب أو الخصم. المبلغ المعتمد هو إجمالي الفاتورة أعلاه.'}</p>}{(receipt.debtAmount ?? 0) > 0 && <p data-testid="receipt-debt" role="status">المدفوع {money(receipt.paidTotal)} · المتبقي على العميل: <b>{money(receipt.debtAmount ?? 0)}</b></p>}{(() => { const r = changeFor(receivedForReceipt, receipt.total); return r.kind === 'change' ? <p data-testid="receipt-change">المستلم {money(Number(receivedForReceipt.replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))))} · الباقي للعميل: <b>{money(r.amount)}</b></p> : null })()}<button disabled={printing} onClick={() => void doPrint(receipt.id)}>{printing ? 'جارٍ الطباعة…' : 'طباعة الفاتورة'}</button></div></div>}
    {receipt && <InvoiceSheet sale={receipt} cashierName={cashierName} gaming={receiptGaming} />}
    <div className="pos-layout">
    <div className="pos-products">
    <p className="pos-hints" data-testid="pos-hints"><span><kbd>F2</kbd> بحث</span><span><kbd>F9</kbd> الانتقال لزر التأكيد</span></p>
    <input ref={searchRef} className="pos-search" aria-label="بحث عن منتج أو باركود" placeholder="ابحث بالاسم أو الباركود" value={search} onChange={(e) => setSearch(e.target.value)} onKeyDown={(e) => { if (e.key !== 'Enter') return; e.preventDefault(); const q = search.trim(); if (!q) return; const exact = products.filter((p) => p.barcode === q); const pick = exact.length === 1 ? exact[0] : shown.length === 1 ? shown[0] : null; if (pick && pick.status !== 'PendingPricing' && shiftId && !(pick.trackStock && pick.stockQuantity <= inCart(pick.id))) { pickProduct(pick.id); setSearch('') } }} />
    {loading && <p aria-live="polite">جاري تحميل المنتجات…</p>}
    {!loading && !error && searching && shown.length === 0 && <p className="ov-empty">لا توجد منتجات مطابقة.</p>}
    <PosCategoryTiles categories={categories} products={sellable} value={tile} onChange={setTile} />
    {!loading && !error && !searching && tile === null && <p className="ov-empty" data-testid="pos-pick-category">اختر تصنيفًا أو ابحث باسم المنتج.</p>}
    <div className="pos-grid">{gridItems.map((p) => {
      const out = p.trackStock && p.stockQuantity <= inCart(p.id)
      // A drink the Admin has not priced yet: the card is there so staff see it, but it cannot be sold at zero.
      const unpriced = p.status === 'PendingPricing'
      const reason = unpriced ? 'بانتظار التسعير' : !shiftId ? 'افتح شيفتك أولًا' : out ? (inCart(p.id) > 0 ? (runningId ? 'كل المتاح أضيف للجلسة' : 'كل المتاح في السلة') : 'نفد المخزون') : ''
      return <div key={p.id} className="pos-card-wrap">
        <button className={`pos-card ${unpriced ? 'is-unpriced' : ''}`} data-testid={unpriced ? 'pos-card-unpriced' : undefined} disabled={busy || !shiftId || out || unpriced || itemBusy} title={reason || undefined} onClick={() => pickProduct(p.id)}>
          <span className="pos-icon" aria-hidden="true"><IconByKey iconKey={iconOf(p)} size={20} /></span>
          <span className="pos-name">{p.name}</span>
          <span className="pos-foot">{unpriced ? <strong className="pos-unpriced">بانتظار التسعير</strong> : <strong>{money(p.salePrice)}</strong>}{p.trackStock && !unpriced && <small className={`pos-stock ${p.stockQuantity <= 0 ? 'is-zero' : ''}`}>{p.stockQuantity <= 0 ? 'نفد المخزون' : `متاح ${p.stockQuantity}`}</small>}</span>
          {out && !unpriced && <small className="pos-reason">{reason}</small>}
        </button>
        <button type="button" className="pos-card-info" aria-label={`تفاصيل ${p.name}`} title="المكوّنات وطريقة التحضير" data-testid="pos-card-info" onClick={() => setCardFor(p)}><ChevronLeft size={15} /></button>
      </div>
    })}</div>
    </div>
    <div className="pos-side">
    <section ref={cartRef} className={`panel pos-cart${cartOverflow ? ' is-overflowing' : ''}`} aria-label="سلة البيع">
      <div className="panel-heading"><div><h2>السلة</h2></div>{lines.length > 0 && <button type="button" className="link-button" disabled={busy} onClick={() => { setCart({}); touchCheckout() }}>تفريغ السلة</button>}</div>
      <label className="pos-session">ربط بجلسة منتهية أو جارية (اختياري)
        {sessionsError && <p role="alert" className="ov-empty" data-testid="pos-sessions-error">تعذر تحميل الجلسات، أعد المحاولة. <button type="button" className="link-button" disabled={busy} onClick={() => setSessionsRetry((n) => n + 1)}>إعادة المحاولة</button></p>}
        <select disabled={busy} value={runningId ? `run:${runningId}` : sessionId} onChange={(e) => chooseSession(e.target.value)}>
          <option value="">بدون جلسة (بيع مباشر)</option>
          {doneSessions.length > 0 && <optgroup label="جلسات منتهية: فاتورة ودفع">{doneSessions.map((s) => <option key={s.id} value={s.id}>{deviceOf(s)} · بدأت {timeOf(s)}</option>)}</optgroup>}
          {runningSessions.length > 0 && <optgroup label="جلسات جارية: إضافة منتجات للجلسة">{runningSessions.map((s) => <option key={s.id} value={`run:${s.id}`}>{deviceOf(s)} · بدأت {timeOf(s)}</option>)}</optgroup>}
        </select></label>
      <div ref={linesRef} className="pos-cart-lines" data-testid="pos-cart-lines">
      {runningId && <p className="modal-note" data-testid="running-session-note"><strong>تضيف الآن إلى جلسة جارية.</strong> كل منتج تضغط عليه يُسجَّل في الجلسة فورًا. يُحاسَب مع وقت اللعب في فاتورة واحدة بعد إنهاء الجلسة من صفحة الأجهزة.</p>}
      {itemsSessionId && itemsError && <p className="admin-login-error" role="alert" data-testid="session-items-error">تعذر تحميل منتجات هذه الجلسة. القائمة قد تكون ناقصة، أعد اختيار الجلسة قبل المتابعة.</p>}
      {runningId && sessionItems.length === 0 && <p className="ov-empty">لم تُضف منتجات لهذه الجلسة بعد.</p>}
      {runningId && sessionItems.map((i) => <div key={i.id} className="pos-line" data-testid="running-item-row"><span className="pos-line-name">{i.productName}<small>{money(i.unitPrice)} × {i.quantity}</small></span><span className="pos-line-total">{money(i.lineTotal)}</span><button aria-label="حذف" className="pos-del" disabled={itemBusy} onClick={() => itemAction(() => removeSessionItem(token, runningId, i.id))}><Trash2 size={14} /></button></div>)}
      {!runningId && lines.length === 0 && <p className="ov-empty">السلة فارغة. اضغط على منتج لإضافته.</p>}
      {missingIds.map((id) => <div key={id} className="pos-line" data-testid="missing-line"><span className="pos-line-name">{knownNames[id] ?? 'منتج'}<small>لم يعد متاحًا - احذفه لإتمام البيع</small></span><span className="pos-qty"><b>{cart[id]}</b></span><span className="pos-line-total">—</span><button aria-label="حذف" className="pos-del" onClick={() => change(id, -(cart[id] ?? 0))}><Trash2 size={14} /></button></div>)}
      {lines.map((l) => { const view = cartLineView({ quantity: l.quantity, salePrice: l.product.salePrice }, quote?.lines.find((q) => q.productId === l.product.id)); return <div key={l.product.id} className="pos-line"><span className="pos-line-name">{l.product.name}<small>{money(view.unitPrice)}{view.specialPrice ? ' · سعر خاص' : ''}</small></span>
        <span className="pos-qty"><button aria-label="إنقاص" onClick={() => change(l.product.id, -1)}><Minus size={14} /></button><b>{l.quantity}</b><button aria-label="زيادة" disabled={l.product.trackStock && l.quantity >= l.product.stockQuantity} onClick={() => change(l.product.id, 1)}><Plus size={14} /></button></span>
        <span className="pos-line-total">{money(view.lineTotal)}</span>
        <button aria-label="حذف" className="pos-del" onClick={() => change(l.product.id, -l.quantity)}><Trash2 size={14} /></button></div> })}
      {!runningId && sessionItemsShown.length > 0 && <div className="pos-session-items"><h3>{`أضيف أثناء الجلسة${(() => { const d = doneSessions.find((x) => x.id === sessionId); const n = d?.currentDeviceId ? deviceNames[d.currentDeviceId] : ''; return n ? ` · ${n}` : '' })()}`}</h3>{Object.values(sessionItemsShown.reduce<Record<string, { key: string; productName: string; unitPrice: number; quantity: number; lineTotal: number }>>((acc, i) => { const key = `${i.productId}|${i.unitPrice}`; const g = acc[key] ?? (acc[key] = { key, productName: i.productName, unitPrice: i.unitPrice, quantity: 0, lineTotal: 0 }); g.quantity += i.quantity; g.lineTotal += i.lineTotal; return acc }, {})).map((g) => <div key={g.key} className="pos-line"><span className="pos-line-name">{g.productName}<small>{money(g.unitPrice)} × {g.quantity}</small></span><span /><span className="pos-line-total">{money(g.lineTotal)}</span><span /></div>)}<p className="ov-empty">تُضاف تلقائيًا إلى الفاتورة.</p></div>}
      </div>
      {!runningId && !sessionId && carried.length > 0 && <div className="pos-session-items" data-testid="pos-carried-drinks"><h3>مشروبات جلسات ملغية</h3>{carriedError && <p role="alert" className="admin-login-error">تعذر تحميل مشروبات الجلسات الملغية. أعد تحميل الصفحة قبل المحاسبة.</p>}{carried.map((row) => { const inCart = carriedInCart.some((picked) => picked.itemId === row.itemId); return <div key={row.itemId} className="pos-carried-line" data-testid="carried-drink-row"><span className="pos-carried-name">{row.productName}<small>{money(row.unitPrice)} × {row.quantity} · {(row.deviceId && deviceNames[row.deviceId]) || 'جلسة'} · {formatClock(row.sessionStartedAt, VENUE_TZ)}</small></span><span /><span className="pos-carried-total">{row.isSellable ? money(row.lineTotal) : 'بانتظار التسعير'}</span><span>{inCart ? 'في الفاتورة' : ''}</span></div> })}<button type="button" className="secondary-button" disabled={busy || carriedWaiting.length === 0} onClick={addCarriedToCart} data-testid="add-carried-drinks">أضفها للفاتورة</button><p className="ov-empty">الجلسة اتلغت والمشروبات لسه عليها: تتحاسب هنا بدون جلسة، ووقتها بس تتخصم من المخزون.</p></div>}
      {runningId && <p className="pos-total" data-testid="running-session-live-total"><span>{liveQuote ? 'إجمالي الجلسة الآن (الوقت + المنتجات)' : 'إجمالي منتجات الجلسة'}</span><b>{money(liveQuote ? liveQuote.total : sessionItemsTotal)}</b></p>}
      {runningId && liveQuote && (liveQuote.gamingAmount ?? 0) > 0 && <p className="ov-empty" data-testid="running-session-gaming">منه وقت لعب {money(liveQuote.gamingAmount ?? 0)} حتى الآن · يُحدَّث تلقائيًا كل ٣٠ ثانية.</p>}
      {runningId && liveQuoteError && <p className="ov-empty" role="status">تعذر تحديث إجمالي الجلسة الآن. المعروض إجمالي المنتجات فقط.</p>}
    </section>
    {!runningId && <section className="panel pos-pay" aria-label="الدفع" data-testid="pos-pay">
      <div className="panel-heading"><div><h2>الدفع</h2></div></div>
      {canDiscount && <div className="form-grid">
        <label>{isAdmin ? 'الخصم (أدمن فقط)' : 'الخصم'}<select value={discountType} onChange={(e) => { setDiscountType(e.target.value as 'None' | 'Fixed' | 'Percent'); touchCheckout() }}><option value="None">بدون</option><option value="Fixed">مبلغ ثابت</option><option value="Percent">نسبة %</option></select></label>
        {discountType !== 'None' && <><label>القيمة<input inputMode="decimal" value={discountValue} onChange={(e) => { setDiscountValue(e.target.value); touchCheckout() }} /></label>
        <label>السبب (مطلوب)<input value={discountReason} onChange={(e) => { setDiscountReason(e.target.value); touchCheckout() }} /></label></>}
        {!isAdmin && discountCap && <p className="ov-empty">أقصى خصم مسموح: {discountCap.products}% من المنتجات و{discountCap.gaming}% من وقت اللعب.</p>}
      </div>}
      {quote ? <p className="pos-total" data-testid="pos-server-total"><span>الإجمالي المستحق</span><b>{money(quote.total)}</b></p>
        : <p className="pos-total"><span>الإجمالي المبدئي</span><b>{money(dueTotal)}</b></p>}
      {quote && (quote.gamingAmount ?? 0) > 0 && <p className="ov-empty">يشمل وقت اللعب {money(quote.gamingAmount ?? 0)}.</p>}
      {quote && quote.discountAmount > 0 && <p className="ov-empty">بعد خصم {money(quote.discountAmount)}.</p>}
      {quoteError && <p role="alert" className="admin-login-error">{quoteError}</p>}
      {quote && quote.warnings.length > 0 && <p role="alert" className="admin-login-error">{quote.warnings.join(' ')}</p>}
      <div className="pos-change" data-testid="pos-change">
        <label>المبلغ المستلم من العميل (ج.م)<input inputMode="decimal" dir="ltr" value={received} onChange={(e) => { setReceived(e.target.value); touchCheckout() }} placeholder="مثال: 200" /></label>
        {(() => { const r = changeFor(received, dueTotal); return r.kind === 'change' ? <p data-testid="pos-change-result">الباقي للعميل: <b>{money(r.amount)}</b></p> : r.kind === 'short' ? <p data-testid="pos-change-result" role="status">المتبقي على العميل: <b>{money(r.amount)}</b> <button type="button" className={`link-button ${allowDebt ? 'is-active' : ''}`} data-testid="pos-allow-debt" aria-pressed={allowDebt} disabled={busy} onClick={() => { setAllowDebt((v) => !v); touchCheckout() }}>{allowDebt ? '✓ دين' : 'دين'}</button></p> : null })()}
        <CustomerPicker token={token} value={customer} onChange={(c) => { setCustomer(c); touchCheckout() }} label="اسم العميل" required={shortPay || special} />
        <label className="special-price-toggle"><input type="checkbox" checked={special} onChange={(e) => { setSpecial(e.target.checked); touchCheckout() }} /> سعر خاص للمقربين</label>
        {special && <small>يُطبَّق السعر الخاص على الأصناف المعتمدة فقط. الباقي بسعره العادي. السعر النهائي يظهر على الفاتورة بعد التأكيد.</small>}
        {sessionId && !quote && <small>هذا المبلغ المبدئي لا يشمل وقت اللعب. الإجمالي النهائي يظهر بعد تأكيد البيع.</small>}
      </div>
      {confirmReason && <p role="alert" className="ov-empty" data-testid="pos-confirm-blocked">{confirmReason}{quoteError && <button type="button" className="link-button" disabled={busy} onClick={() => { setQuoteError(''); setQuoteRetry((n) => n + 1) }}>إعادة المحاولة</button>}</p>}
      <button ref={confirmRef} className="primary-button" disabled={busy || !!confirmReason} onClick={pay}>{busy ? 'جارٍ الدفع…' : 'تأكيد البيع نقدًا'}</button>
    </section>}
    </div>
    </div>
    {cardFor && <ProductCardSheet token={token} product={cardFor} onClose={() => setCardFor(null)}
      extras={products.filter((p) => p.status !== 'PendingPricing' && p.id !== cardFor.id && p.category === 'إضافات')}
      onAddExtra={(extra) => { pickProduct(extra.id); setCardFor(null) }} />}
    {!cartInView && (lines.length > 0 || (runningId !== '' && sessionItems.length > 0)) && <button type="button" className="pos-cart-fab" data-testid="pos-cart-fab" onClick={() => cartRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })}><span>{runningId ? 'منتجات الجلسة' : 'عرض السلة'} · {lines.reduce((n, l) => n + l.quantity, 0) || sessionItems.length}</span><b>{money(runningId ? sessionItemsTotal : dueTotal)}</b></button>}
  </div>
}
