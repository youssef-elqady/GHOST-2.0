'use client'

import { SECTIONS, OTHER_SECTION, sectionOf, type SectionId } from '@/lib/categories'
import { SectionIcon } from '@/components/product-thumb'

export type SectionFilter = 'all' | SectionId

/** One-click section filter. Only sections that have products are shown, with their count. */
export function SectionTabs({ products, value, onChange }: { products: { category: string; name: string }[]; value: SectionFilter; onChange: (v: SectionFilter) => void }) {
  const counts = new Map<SectionId, number>()
  for (const p of products) { const id = sectionOf(p.category, p.name); counts.set(id, (counts.get(id) ?? 0) + 1) }
  const tabs = [...SECTIONS, OTHER_SECTION].filter((s) => (counts.get(s.id) ?? 0) > 0)
  return <div className="section-tabs" role="tablist" aria-label="أقسام المنتجات">
    <button type="button" role="tab" aria-selected={value === 'all'} className={value === 'all' ? 'is-active' : ''} onClick={() => onChange('all')}>الكل <small>{products.length}</small></button>
    {tabs.map((s) => <button key={s.id} type="button" role="tab" aria-selected={value === s.id} className={value === s.id ? 'is-active' : ''} onClick={() => onChange(s.id)}><SectionIcon id={s.id} size={15} />{s.label} <small>{counts.get(s.id)}</small></button>)}
  </div>
}
