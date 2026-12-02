'use client'

import { SECTIONS, OTHER_SECTION, sectionOf, type SectionId } from '@/lib/categories'
import { SectionIcon } from '@/components/product-thumb'

/** The POS category grid: ten fixed tiles in the owner's order, always visible. An empty tile is greyed and cannot be tapped.
 *  "أخرى" appears only when some product falls outside the ten. Tapping the selected tile again closes it. */
export function PosCategoryTiles({ products, value, onChange }: { products: { category: string; name: string }[]; value: SectionId | null; onChange: (v: SectionId | null) => void }) {
  const counts = new Map<SectionId, number>()
  for (const p of products) { const id = sectionOf(p.category, p.name); counts.set(id, (counts.get(id) ?? 0) + 1) }
  const tiles = [...SECTIONS, ...((counts.get('other') ?? 0) > 0 ? [OTHER_SECTION] : [])]
  return <div className="pos-tiles" role="group" aria-label="تصنيفات المشروبات" data-testid="pos-tiles">
    {tiles.map((s) => {
      const n = counts.get(s.id) ?? 0
      const active = value === s.id
      return <button key={s.id} type="button" className={`pos-tile ${active ? 'is-active' : ''}`} disabled={n === 0} aria-pressed={active} data-testid={`pos-tile-${s.id}`} onClick={() => onChange(active ? null : s.id)}>
        <span className="pos-tile-icon" aria-hidden="true"><SectionIcon id={s.id} size={22} /></span>
        <span className="pos-tile-name">{s.label}</span>
        <small className="pos-tile-count">{n}</small>
      </button>
    })}
  </div>
}
