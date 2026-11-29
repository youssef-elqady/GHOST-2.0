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
  const [sectionFilter, setSectionFilter] = useState<SectionFilter>('all')

  useEffect(() => { getProducts(token).then((p) => setProducts(p.filter((x) => x.status === 'Active'))).catch(() => undefined) }, [token])
  useEffect(() => {
    let cancelled = false
    listSessionItems(token, sessionId).then((x) => { if (!cancelled) setItems(x) }).catch(() => undefined)
    return () => { cancelled = true }
  }, [token, sessionId, revision])

  async function act(action: () => Promise<unknown>) {
    if (busy) return
    setBusy(true); setError('')
    try { await action(); setRevision((r) => r + 1) } catch (e) { setError(e instanceof Error ? e.message : 'تعذر إكمال العملية.') } finally { setBusy(false) }
  }
  const taken = (id: string) => items.filter((i) => i.productId === id).reduce((n, i) => n + i.quantity, 0)
  const total = items.reduce((n, i) => n + i.lineTotal, 0)

  return <section className="session-items" aria-label="منتجات الجلسة">
    <h3>إضافة منتجات لهذه الجلسة{deviceName ? ` · ${deviceName}` : ''}</h3>
    <SectionTabs products={products} value={sectionFilter} onChange={setSectionFilter} />
    {groupProducts(products, sectionFilter).map((g) => <div key={g.id} className="session-items-section"><h4>{g.label}</h4>
      <div className="session-items-grid">{g.categories.flatMap((c) => c.items).map((p) => {
        const out = p.trackStock && taken(p.id) >= p.stockQuantity
        return <button key={p.id} type="button" className="session-item-btn" disabled={busy || out} title={out ? 'نفد المخزون' : undefined} onClick={() => act(() => addSessionItem(token, sessionId, p.id, 1))}>
          <span>{p.name}</span><small>{formatMoney(p.salePrice)}</small>
        </button>
      })}</div></div>)}
    {items.length > 0 && <div className="session-items-list">
      {items.map((i) => <div key={i.id} className="pos-line"><span className="pos-line-name">{i.productName}<small>{formatMoney(i.unitPrice)} × {i.quantity}</small></span>
        <span className="pos-qty"><button aria-label="إنقاص" disabled={busy} onClick={() => act(async () => { await removeSessionItem(token, sessionId, i.id); if (i.quantity > 1) await addSessionItem(token, sessionId, i.productId, i.quantity - 1) })}><Minus size={14} /></button><b>{i.quantity}</b><button aria-label="زيادة" disabled={busy} onClick={() => act(() => addSessionItem(token, sessionId, i.productId, 1))}><Plus size={14} /></button></span>
        <span className="pos-line-total">{formatMoney(i.lineTotal)}</span>
        <button aria-label="حذف" className="pos-del" disabled={busy} onClick={() => act(() => removeSessionItem(token, sessionId, i.id))}><Trash2 size={14} /></button></div>)}
      <p className="pos-total"><span>إجمالي المنتجات</span><b>{formatMoney(total)}</b></p>
    </div>}
    {error && <p className="admin-login-error" role="alert">{error}</p>}
  </section>
}
