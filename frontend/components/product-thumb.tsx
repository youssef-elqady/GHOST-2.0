import { Blend, Cake, Citrus, Coffee, Cookie, CupSoda, IceCreamCone, Martini, Package, Plus, Snowflake } from 'lucide-react'
import { sectionOf, type SectionId } from '@/lib/categories'

export function SectionIcon({ id, size = 18 }: { id: SectionId; size?: number }) {
  switch (id) {
    case 'fresh': return <Citrus size={size} aria-hidden="true" />
    case 'smoothie': return <Blend size={size} aria-hidden="true" />
    case 'mojito': return <Martini size={size} aria-hidden="true" />
    case 'shake': return <IceCreamCone size={size} aria-hidden="true" />
    case 'cold': return <Snowflake size={size} aria-hidden="true" />
    case 'hot': return <Coffee size={size} aria-hidden="true" />
    case 'ready': return <CupSoda size={size} aria-hidden="true" />
    case 'sweets': return <Cake size={size} aria-hidden="true" />
    case 'snacks': return <Cookie size={size} aria-hidden="true" />
    case 'extras': return <Plus size={size} aria-hidden="true" />
    default: return <Package size={size} aria-hidden="true" />
  }
}

/** Small category icon next to a product name. */
export function ProductThumb({ category, name, size = 34 }: { category: string; name: string; size?: number }) {
  return <span className="product-thumb is-icon" style={{ width: size, height: size }}><SectionIcon id={sectionOf(category, name)} size={Math.round(size * 0.5)} /></span>
}
