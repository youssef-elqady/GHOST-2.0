/**
 * The staff intake product picker, as plain functions so the behaviour can be tested without a browser.
 *
 * Why the list opens whole: a field that shows nothing until you type reads as "there is no list here, and خامات and
 * منتجات are the same thing" (owner's screenshot, 5 Dec 2026). So an empty box lists everything, and typing narrows it.
 */

/** Safety cap on a typed search. High on purpose: the tabs count their matches, so a low cap would show a wrong count. */
export const INTAKE_MATCH_LIMIT = 100

/**
 * Arabic-safe comparison form: strips the marks a person types differently from what is stored, folds the hamza and
 * taa-marbuta spellings, and collapses spacing. Never used for display, only for matching.
 */
export function normalizeIntakeSearch(text: string): string {
  return text
    .replace(/[\u064B-\u0652\u0640]/g, '')
    .replace(/[أإآ]/g, 'ا')
    .replace(/ؤ/g, 'و')
    .replace(/ئ/g, 'ي')
    .replace(/ى/g, 'ي')
    .replace(/ة/g, 'ه')
    .replace(/\s+/g, ' ')
    .trim()
    .toLowerCase()
}

/** Rows to show for what is in the box: everything when it is empty, up to the limit once something is typed. */
export function intakeMatches<T extends { name: string }>(products: T[], query: string, limit = INTAKE_MATCH_LIMIT): T[] {
  const needle = normalizeIntakeSearch(query)
  if (needle === '') return products
  return products.filter((p) => normalizeIntakeSearch(p.name).includes(needle)).slice(0, limit)
}

export type IntakeTab = 'ingredients' | 'ready'
export const INTAKE_TABS: { id: IntakeTab; label: string }[] = [
  { id: 'ingredients', label: 'خامات' },
  { id: 'ready', label: 'منتجات جاهزة' },
]

/** How many matches each tab holds, so both tabs show their size without a scroll. */
export function intakeTabCounts<T extends { isIngredient?: boolean }>(matches: T[]): Record<IntakeTab, number> {
  const ingredients = matches.filter((p) => p.isIngredient).length
  return { ingredients, ready: matches.length - ingredients }
}

/** Rows of one tab. */
export function intakeTabRows<T extends { isIngredient?: boolean }>(matches: T[], tab: IntakeTab): T[] {
  return matches.filter((p) => Boolean(p.isIngredient) === (tab === 'ingredients'))
}

/**
 * The tab that is actually shown: the one the user chose, unless it has nothing for what was typed and the other tab
 * has, in which case the typed search jumps to the tab that has the match instead of showing an empty list.
 */
export function intakeEffectiveTab(chosen: IntakeTab, counts: Record<IntakeTab, number>): IntakeTab {
  const other: IntakeTab = chosen === 'ingredients' ? 'ready' : 'ingredients'
  return counts[chosen] === 0 && counts[other] > 0 ? other : chosen
}

/** Switches between the two tabs (the keyboard path: Left or Right arrow in the search box). */
export function otherIntakeTab(tab: IntakeTab): IntakeTab {
  return tab === 'ingredients' ? 'ready' : 'ingredients'
}

/** Moves the highlighted row and keeps it inside the list. -1 means nothing is highlighted. */
export function nextIntakeOption(current: number, count: number, key: 'ArrowDown' | 'ArrowUp'): number {
  if (count <= 0) return -1
  if (key === 'ArrowDown') return Math.min(current + 1, count - 1)
  return Math.max(current - 1, 0)
}
