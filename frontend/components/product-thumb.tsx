import { Citrus, Coffee, Cookie, GlassWater, Package, Snowflake } from 'lucide-react'
import { sectionOf, type SectionId } from '@/lib/categories'

export function SectionIcon({ id, size = 18 }: { id: SectionId; size?: number }) {
  switch (id) {
    case 'fridge': return <Snowflake size={size} aria-hidden="true" />
    case 'made': return <GlassWater size={size} aria-hidden="true" />
    case 'hot': return <Coffee size={size} aria-hidden="true" />
    case 'fresh': return <Citrus size={size} aria-hidden="true" />
    case 'snacks': return <Cookie size={size} aria-hidden="true" />
    default: return <Package size={size} aria-hidden="true" />
  }
}

/** Small category icon next to a product name. */
export function ProductThumb({ category, name, size = 34 }: { category: string; name: string; size?: number }) {
  return <span className="product-thumb is-icon" style={{ width: size, height: size }}><SectionIcon id={sectionOf(category, name)} size={Math.round(size * 0.5)} /></span>
}
