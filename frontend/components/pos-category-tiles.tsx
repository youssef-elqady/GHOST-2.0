'use client'

import { IconByKey } from '@/components/product-thumb'
import { OTHER_TILE, tileKeyOf } from '@/lib/tiles'
import type { ApiCategory } from '@/lib/api-v2'

/** The POS category grid: the admin's tiles in their order, always visible (hidden ones are not shown). An empty tile is greyed and cannot be tapped.
 *  "أخرى" appears only when some product falls outside every tile. Tapping the selected tile again closes it. */
export function PosCategoryTiles({ categories, products, value, onChange }: { categories: ApiCategory[]; products: { category: string; name: string }[]; value: string | null; onChange: (v: string | null) => void }) {
  const counts = new Map<string, number>()
  for (const p of products) { const id = tileKeyOf(categories, p.category, p.name); counts.set(id, (counts.get(id) ?? 0) + 1) }
  const tiles = [...categories.filter((c) => !c.isHidden).sort((a, b) => a.sortOrder - b.sortOrder), ...((counts.get(OTHER_TILE) ?? 0) > 0 ? [{ id: OTHER_TILE, name: 'أخرى', iconKey: 'package', builtInKey: OTHER_TILE }] : [])]
  return <div className="pos-tiles" role="group" aria-label="تصنيفات المشروبات" data-testid="pos-tiles">
    {tiles.map((s) => {
      const n = counts.get(s.id) ?? 0
      const active = value === s.id
      const testKey = s.builtInKey ?? s.id
      return <button key={s.id} type="button" className={`pos-tile ${active ? 'is-active' : ''}`} disabled={n === 0} aria-pressed={active} data-testid={`pos-tile-${testKey}`} onClick={() => onChange(active ? null : s.id)}>
        <span className="pos-tile-icon" aria-hidden="true"><IconByKey iconKey={s.iconKey} size={22} /></span>
        <span className="pos-tile-name">{s.name}</span>
        <small className="pos-tile-count">{n}</small>
      </button>
    })}
  </div>
}
