/**
 * The one period control the money screens share (owner, 13 Dec 2026): today, last week, the current month, or a custom
 * from-to range, and the screen opens on today. Pure date arithmetic on yyyy-mm-dd strings, so the presets mean the same
 * thing on every screen and can be tested without a browser.
 */

export type PeriodPreset = 'today' | 'last-week' | 'month' | 'custom'

/** Inclusive calendar days on the venue's clock. */
export type PeriodRange = { from: string; to: string }

export const PERIOD_PRESETS: { key: PeriodPreset; label: string }[] = [
  { key: 'today', label: 'اليوم' },
  { key: 'last-week', label: 'آخر أسبوع' },
  { key: 'month', label: 'الشهر الحالي' },
  { key: 'custom', label: 'فترة مخصصة' },
]

/**
 * How the fourth figure on the strip is read, and the only place his answer changes it:
 *  - 'live'      = the drawer as it stands right now (the treasury pool: open drawer + the last closed shift's remainder +
 *                  money that came in at the treasury level). A balance, not a flow, so it does not move with the period.
 *  - 'collected' = what was collected out of the treasury inside the chosen period. A flow.
 * The owner has not answered yet, so the strip shows the live balance.
 */
export const DRAWER_FIGURE_MODE: 'live' | 'collected' = 'live'

const pad = (value: number) => String(value).padStart(2, '0')

const toYmd = (date: Date) => `${date.getUTCFullYear()}-${pad(date.getUTCMonth() + 1)}-${pad(date.getUTCDate())}`

const parseYmd = (day: string) => {
  const [y, m, d] = day.split('-').map(Number)
  return new Date(Date.UTC(y, m - 1, d))
}

const addDays = (day: string, days: number) => {
  const date = parseYmd(day)
  date.setUTCDate(date.getUTCDate() + days)
  return toYmd(date)
}

/** The range a preset stands for, given today's calendar day on the venue's clock. */
export function rangeFor(preset: Exclude<PeriodPreset, 'custom'>, today: string): PeriodRange {
  if (preset === 'today') return { from: today, to: today }
  if (preset === 'last-week') return { from: addDays(today, -6), to: today }
  // The current month up to today: a month that has not finished cannot promise the days after today.
  return { from: `${today.slice(0, 7)}-01`, to: today }
}

/** True when the range is a real, ordered pair of days. */
export function isValidRange(range: PeriodRange): boolean {
  return Boolean(range.from) && Boolean(range.to) && range.to >= range.from
}
