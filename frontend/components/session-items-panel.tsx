'use client'

import { useEffect, useState } from 'react'
import { Minus, Plus, Trash2 } from 'lucide-react'
import { SectionTabs, type SectionFilter } from '@/components/section-tabs'
import { groupProducts } from '@/lib/categories'
import { formatMoney } from '@/components/session-live'
import { addSessionItem, getProducts, listSessionItems, removeSessionItem, type ApiProduct, type ApiSessionItem } from '@/lib/ghost-api'

/** Add drinks and snacks to a session while it runs. They join the final invoice on the server, once. */
export function SessionItemsPanel({ token, sessionId, deviceName }: { token: string; sessionId: string; deviceName?: string }) {
  const [products, setProducts] = useState<ApiProduct[]>([])
  const [items, setItems] = useState<ApiSessionItem[]>([])
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [revision, setRevision] = useState(0)
  const [search, setSearch] = useState('')
  const [sectionFilter, setSectionFilter] = useState<SectionFilter>('all')

  useEffect(() => { getProducts(token).then((p) => setProducts(p.filter((x) => x.status === 'Active'))).catch(() => setError('تعذر تحميل المنتجات.')) }, [token])
  useEffect(() => {
    let cancelled = false
    listSessionItems(token, sessionId).then((x) => { if (!cancelled) setItems(x) }).catch(() => { if (!cancelled) setError('تعذر تحميل منتجات الجلسة. القائمة قد تكون ناقصة.') })
    return () => { cancelled = true }
  }, [token, sessionId, revision])

  async function act(action: () => Promise<unknown>) {
    if (busy) return
    setBusy(true); setError('')
    try { await action(); setRevision((r) => r + 1) } catch (e) { setError(e instanceof Error ? e.message : 'تعذر إكمال العملية.') } finally { setBusy(false) }
  }
  const taken = (id: string) => items.filter((i) => i.productId === id).reduce((n, i) => n + i.quantity, 0)
  // One row per product and price, with its quantity. Display only: the stored session items are unchanged.
  const groups = Object.values(items.reduce<Record<string, { key: string; productId: string; productName: string; unitPrice: number; quantity: number; lineTotal: number; rows: ApiSessionItem[] }>>((acc, i) => {
    const key = `${i.productId}|${i.unitPrice}`
    const g = acc[key] ?? (acc[key] = { key, productId: i.productId, productName: i.productName, unitPrice: i.unitPrice, quantity: 0, lineTotal: 0, rows: [] })
    g.quantity += i.quantity; g.lineTotal += i.lineTotal; g.rows.push(i)
    return acc
  }, {}))
  const total = items.reduce((n, i) => n + i.lineTotal, 0)

  return <section className="session-items" aria-label="منتجات الجلسة">
    <h3>إضافة منتجات لهذه الجلسة{deviceName ? ` · ${deviceName}` : ''}</h3>
    <input className="pos-search" aria-label="بحث عن منتج" placeholder="ابحث عن منتج" value={search} onChange={(e) => setSearch(e.target.value)} />
    <SectionTabs products={products} value={sectionFilter} onChange={setSectionFilter} />
    {groupProducts(products.filter((x) => !search.trim() || x.name.toLowerCase().includes(search.trim().toLowerCase())), sectionFilter).map((g) => <div key={g.id} className="session-items-section"><h4>{g.label}</h4>
      <div className="session-items-grid">{g.categories.flatMap((c) => c.items).map((p) => {
        const out = p.trackStock && taken(p.id) >= p.stockQuantity
        return <button key={p.id} type="button" className="session-item-btn" disabled={busy || out} title={out ? 'نفد المخزون' : undefined} onClick={() => act(() => addSessionItem(token, sessionId, p.id, 1))}>
          <span>{p.name}</span><small>{formatMoney(p.salePrice)}</small>
        </button>
      })}</div></div>)}
    {items.length > 0 && <div className="session-items-list">
      <div className="session-items-scroll" data-testid="session-items-scroll">
      {groups.map((g) => <div key={g.key} className="pos-line" data-testid="session-item-row"><span className="pos-line-name">{g.productName}<small>{formatMoney(g.unitPrice)} × {g.quantity}</small></span>
        <span className="pos-qty"><button aria-label="إنقاص" disabled={busy} onClick={() => act(async () => { const last = g.rows[g.rows.length - 1]; await removeSessionItem(token, sessionId, last.id); if (last.quantity > 1) await addSessionItem(token, sessionId, last.productId, last.quantity - 1) })}><Minus size={14} /></button><b>{g.quantity}</b><button aria-label="زيادة" disabled={busy} onClick={() => act(() => addSessionItem(token, sessionId, g.productId, 1))}><Plus size={14} /></button></span>
        <span className="pos-line-total">{formatMoney(g.lineTotal)}</span>
        <button aria-label="حذف" className="pos-del" disabled={busy} onClick={() => act(async () => { for (const r of g.rows) await removeSessionItem(token, sessionId, r.id) })}><Trash2 size={14} /></button></div>)}
      </div>
      <p className="pos-total"><span>إجمالي المنتجات</span><b>{formatMoney(total)}</b></p>
    </div>}
    {error && <p className="admin-login-error" role="alert">{error}</p>}
  </section>
}
