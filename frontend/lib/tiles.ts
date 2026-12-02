import { SECTIONS, sectionOf } from './categories.ts'
import type { ApiCategory } from './api-v2.ts'

/** Built-in ten, used until (or if) the category list cannot be loaded. Their id is their built-in key. */
const ICON_OF: Record<string, string> = { fresh: 'citrus', smoothie: 'blend', mojito: 'martini', shake: 'ice-cream', cold: 'snowflake', hot: 'coffee', ready: 'cup-soda', sweets: 'cake', snacks: 'cookie', extras: 'plus' }
export const DEFAULT_CATEGORIES: ApiCategory[] = SECTIONS.map((s, i) => ({ id: s.id, name: s.label, iconKey: ICON_OF[s.id] ?? 'package', sortOrder: i + 1, isHidden: false, builtInKey: s.id }))
export const OTHER_TILE = 'other'

const norm = (s: string) => s.replace(/[\u064B-\u065F\u0640]/g, '').replace(/[أإآ]/g, 'ا').replace(/ة/g, 'ه').replace(/ى/g, 'ي').replace(/\s+/g, ' ').trim()

/** Which tile a product belongs to: an exact category-name match first (so renamed and custom tiles work), then the legacy word mapping to a built-in tile. */
export function tileKeyOf(cats: ApiCategory[], category: string, name = ''): string {
  const c = norm(category)
  const exact = cats.find((x) => norm(x.name) === c)
  if (exact) return exact.id
  const section = sectionOf(category, name)
  if (section !== 'other') { const built = cats.find((x) => x.builtInKey === section); if (built) return built.id }
  return OTHER_TILE
}
