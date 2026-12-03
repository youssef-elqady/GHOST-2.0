/** How an ingredient is measured, in the words the owner uses (3 Dec 2026 22:46).
 *
 * Every ingredient is kept in one base unit: grams, millilitres or pieces. A pack only says how much of that base unit
 * one carton, pack or jar holds, so the screens can say "4 كرتونة" while the stock stays 4000 مل.
 */
export type UnitKindName = 'Weight' | 'Volume' | 'Piece'

export const unitKindLabel = (kind: UnitKindName | null | undefined): string =>
  kind === 'Weight' ? 'وزن' : kind === 'Volume' ? 'حجم' : kind === 'Piece' ? 'قطعة' : 'غير محددة'

/** The base unit a kind is kept in, matching the server's own labels. */
export const baseUnitFor = (kind: UnitKindName | null | undefined): string =>
  kind === 'Weight' ? 'جم' : kind === 'Volume' ? 'مل' : kind === 'Piece' ? 'قطعة' : ''

/** How many whole packs a stock figure makes, or null when the ingredient has no pack defined.
 *
 * 4000 مل with a 1000 مل carton is 4 cartons; 4750 مل is 4.75 cartons, which is shown as it is rather than rounded away.
 */
export function packsInStock(stock: number, packSize: number | null | undefined): number | null {
  if (!packSize || packSize <= 0) return null
  return Math.round((stock / packSize) * 1000) / 1000
}

/** The stock as a person reads it: the base unit always, plus the packs when a pack is defined. */
export function stockLabel(stock: number, unit: string, packName: string | null | undefined, packSize: number | null | undefined, digits: (n: number) => string): string {
  const base = `${digits(stock)} ${unit}`.trim()
  const packs = packsInStock(stock, packSize)
  if (packs === null) return base
  return `${base} · ${digits(packs)} ${packName?.trim() || 'عبوة'}`
}

/** What one pack of this ingredient costs at the current cost per base unit. */
export function packCost(avgCost: number, packSize: number | null | undefined): number | null {
  if (!packSize || packSize <= 0) return null
  return Math.round(avgCost * packSize * 100) / 100
}
