import { Apple, Beer, Blend, Cake, Candy, Cherry, Citrus, Coffee, Cookie, CupSoda, Droplet, Flame, IceCreamCone, Leaf, Martini, Milk, Package, Pizza, Plus, Popcorn, Sandwich, Snowflake, Soup, Sparkles, Wine } from 'lucide-react'
import type { ComponentType } from 'react'
import { sectionOf, type SectionId } from '@/lib/categories'

type IconType = ComponentType<{ size?: number; 'aria-hidden'?: boolean | 'true' }>
/** The icon whitelist the server accepts (ProductCategory.AllowedIcons). Unknown keys fall back to a box. */
export const ICONS: Record<string, IconType> = {
  citrus: Citrus, blend: Blend, martini: Martini, 'ice-cream': IceCreamCone, snowflake: Snowflake, coffee: Coffee, 'cup-soda': CupSoda, cake: Cake, cookie: Cookie, plus: Plus,
  package: Package, wine: Wine, beer: Beer, candy: Candy, milk: Milk, sandwich: Sandwich, soup: Soup, leaf: Leaf, pizza: Pizza, sparkles: Sparkles, droplet: Droplet, flame: Flame, cherry: Cherry, apple: Apple, popcorn: Popcorn,
}
export function IconByKey({ iconKey, size = 20 }: { iconKey: string; size?: number }) { const I = ICONS[iconKey] ?? Package; return <I size={size} aria-hidden="true" /> }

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
