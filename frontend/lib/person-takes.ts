import { foldName } from './customer-search.ts'
import type { PersonTakeLine } from './api-manual-debts.ts'

/**
 * The owner's children are not staff (owner, 11 Dec 2026): what they take is a debt on their name and the father
 * settles it. The screen settles one line at a time - oldest first, the way a shop settles a tab - so the money always
 * lands on a debt the server can match, and a settle never has to be split across calls that could half-fail.
 */
export function nextLineToSettle(lines: PersonTakeLine[]): PersonTakeLine | null {
  const open = lines.filter((l) => l.remaining > 0).sort((a, b) => a.takenAt.localeCompare(b.takenAt))
  return open[0] ?? null
}

/** What actually goes against the picked line: never more than that line still owes. */
export function settleAmountFor(line: PersonTakeLine, asked: number): number {
  if (!Number.isFinite(asked) || asked <= 0) return 0
  return Math.min(asked, line.remaining)
}

/** True when the ask is more than one line owes, so the screen can say the rest stays on the name. */
export function settleSpillsOver(line: PersonTakeLine, asked: number): boolean {
  return Number.isFinite(asked) && asked > line.remaining
}

/** The name is picked from the people already on the ledger; typing filters them by the same folded-name rule. */
export function personMatches(people: { id: string; name: string }[], query: string, picked: { id: string } | null, limit = 6) {
  if (picked) return []
  const folded = foldName(query)
  if (!folded) return []
  return people.filter((p) => foldName(p.name).includes(folded)).slice(0, limit)
}

/** Goods are charged at the shelf price, so only products with a shelf price can be put on a name. */
export function chargeableProducts<T extends { salePrice: number }>(products: T[]): T[] {
  return products.filter((p) => Number.isFinite(p.salePrice) && p.salePrice > 0)
}

/** A cash take is whole money out of the open drawer, so it must be a positive amount. */
export function takeAmountValid(amount: number): boolean {
  return Number.isFinite(amount) && amount > 0
}

/**
 * One goods line as the Admin reads it: what the product was, how many, and what it cost, in that order and each number
 * on its own. The server sends the line as "name × 2 = 30.00", and in a right-to-left cell the numbers and the × and =
 * around them reorder under bidi, so the line reads scrambled (main, 11 Dec 2026). Parsing the format I ship in the
 * handler lets the screen put each part in its own place with the numbers isolated.
 */
export function takeItemLine(item: string): { name: string; quantity: string; amount: number | null } {
  const m = /^(.*?)\s*×\s*([0-9\u0660-\u0669][0-9\u0660-\u0669.,]*)\s*=\s*([0-9\u0660-\u0669][0-9\u0660-\u0669.,]*)$/.exec(item.trim())
  if (!m) return { name: item.trim(), quantity: '', amount: null }
  const amount = Number(m[3].replace(/[\u0660-\u0669]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d))).replace(/[٬،]/g, '').replace('٫', '.'))
  return { name: m[1].trim(), quantity: m[2], amount: Number.isFinite(amount) ? amount : null }
}
