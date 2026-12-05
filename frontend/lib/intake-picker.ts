/**
 * The staff intake product picker, as plain functions so the behaviour can be tested without a browser.
 *
 * Why the list opens whole: a field that shows nothing until you type reads as "there is no list here, and خامات and
 * منتجات are the same thing" (owner's screenshot, 5 Dec 2026). So an empty box lists everything, and typing narrows it.
 */

/** How many rows a typed search shows. An empty box is not capped: that is the browse case. */
export const INTAKE_MATCH_LIMIT = 8

/**
 * Arabic-safe comparison form: strips the marks a person types differently from what is stored, folds the hamza and
 * taa-marbuta spellings, and collapses spacing. Never used for display, only for matching.
 */
export function normalizeIntakeSearch(text: string): string {
  return text
    .replace(/[\u064B-\u0652\u0640]/g, '')
    .replace(/[أإآ]/g, 'ا')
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

/**
 * خامات first (what a delivery usually is), then ready-made items, so a long list reads in two short groups.
 * A group with no rows is dropped rather than left as a bare heading.
 */
export function intakeGroups<T extends { isIngredient?: boolean }>(matches: T[]): { label: string; rows: T[] }[] {
  return [
    { label: 'خامات', rows: matches.filter((p) => p.isIngredient) },
    { label: 'منتجات جاهزة', rows: matches.filter((p) => !p.isIngredient) },
  ].filter((g) => g.rows.length > 0)
}

/** The arrow keys walk the groups in reading order, so this is the list they move through. */
export function intakeFlat<T>(groups: { rows: T[] }[]): T[] {
  return groups.flatMap((g) => g.rows)
}

/** Moves the highlighted row and keeps it inside the list. -1 means nothing is highlighted. */
export function nextIntakeOption(current: number, count: number, key: 'ArrowDown' | 'ArrowUp'): number {
  if (count <= 0) return -1
  if (key === 'ArrowDown') return Math.min(current + 1, count - 1)
  return Math.max(current - 1, 0)
}

export type IntakeSlot = { top: number; bottom: number; header: boolean }

/**
 * A group title must never be the last thing visible in the scroll box with no row under it (it reads as a cut-off
 * label). Slots are the box's children in order, tops/bottoms relative to the scrolled content. Returns the scrollTop that
 * brings such a header to the top of the box, or the end of the box's range, or null when nothing is stranded.
 */
export function strandedHeaderFix(slots: IntakeSlot[], scrollTop: number, height: number, maxScroll: number): number | null {
  const viewBottom = scrollTop + height
  for (let i = 0; i < slots.length; i++) {
    const s = slots[i]
    if (!s.header || s.top >= viewBottom || s.bottom <= scrollTop) continue
    const next = slots[i + 1]
    // a sliver of the row does not count: at least half of it (up to 20px) must be inside the box
    const rowShown = next && !next.header && next.top + Math.min((next.bottom - next.top) / 2, 20) <= viewBottom
    if (rowShown) continue
    return Math.min(s.top, maxScroll)
  }
  return null
}
