/**
 * One date shape for every screen (owner, 4 Dec 2026).
 *
 * The product used to print four different shapes for the same day ("2026/12/04 5:01 ص", "03/12/2026",
 * "mm/dd/yyyy", "2026-12"), and a numeric day/month pair reorders itself under bidi, so "09/06/2026" could be read
 * two ways. Every date the product shows now comes through here:
 *
 *   table cell, date only       4 ديسمبر 2026
 *   table cell, date and time   4 ديسمبر 2026، 5:01 ص
 *   clock time on its own       5:01 ص
 *   chart axis / compact label  4 ديسمبر
 *   month                        ديسمبر 2026
 *
 * A native date input keeps the browser's own mask; `DateField` sets its language explicitly and echoes this shape
 * beside it, so the venue PC's Windows language cannot change what the cashier reads.
 */
import type { DigitMode } from './admin-format.ts'

const LOCALE: Record<DigitMode, string> = { western: 'ar-EG-u-nu-latn', arabic: 'ar-EG' }

type Kind = 'day' | 'dayTime' | 'clock' | 'dayMonth' | 'month'

const OPTIONS: Record<Kind, Intl.DateTimeFormatOptions> = {
  day: { day: 'numeric', month: 'short', year: 'numeric' },
  dayTime: { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' },
  clock: { hour: '2-digit', minute: '2-digit' },
  dayMonth: { day: 'numeric', month: 'short' },
  month: { month: 'short', year: 'numeric' },
}

// One formatter per (kind, digits, timezone): building an Intl formatter per table cell made long lists slow.
const cache = new Map<string, Intl.DateTimeFormat>()

function formatter(kind: Kind, mode: DigitMode, timezone: string) {
  const key = `${kind}|${mode}|${timezone}`
  let f = cache.get(key)
  if (!f) {
    f = new Intl.DateTimeFormat(LOCALE[mode], { ...OPTIONS[kind], timeZone: timezone })
    cache.set(key, f)
  }
  return f
}

const at = (iso: string) => new Date(iso)

/** "4 ديسمبر 2026" — a calendar day. */
export function formatDay(iso: string, timezone: string, mode: DigitMode = 'western'): string {
  const d = at(iso)
  return Number.isNaN(d.getTime()) ? '—' : formatter('day', mode, timezone).format(d)
}

/** "4 ديسمبر 2026، 5:01 ص" — a moment: a day and the clock time on it. */
export function formatDayTime(iso: string, timezone: string, mode: DigitMode = 'western'): string {
  const d = at(iso)
  if (Number.isNaN(d.getTime())) return '—'
  return `${formatter('day', mode, timezone).format(d)}، ${formatter('clock', mode, timezone).format(d)}`
}

/** "5:01 ص" — a clock time with no day, for today's timeline and live rows. */
export function formatClock(iso: string, timezone: string, mode: DigitMode = 'western'): string {
  const d = at(iso)
  return Number.isNaN(d.getTime()) ? '—' : formatter('clock', mode, timezone).format(d)
}

/** "4 ديسمبر" — a compact day label for a chart axis, where the year is in the heading. */
export function formatDayMonth(iso: string, timezone: string, mode: DigitMode = 'western'): string {
  const d = at(iso)
  return Number.isNaN(d.getTime()) ? '—' : formatter('dayMonth', mode, timezone).format(d)
}

/** "ديسمبر 2026" — a whole month, from the YYYY-MM the API and the month input use. */
export function formatMonth(ym: string, mode: DigitMode = 'western'): string {
  const [y, m] = ym.split('-').map(Number)
  if (!y || !m) return ym
  return new Intl.DateTimeFormat(LOCALE[mode], { ...OPTIONS.month, timeZone: 'UTC' }).format(new Date(Date.UTC(y, m - 1, 15, 12)))
}

/** The midday instant of a YYYY-MM-DD day, so a display formatter never lands on the day before. */
export const dayInstant = (ymd: string) => `${ymd}T12:00:00Z`

/** The venue's own timezone. Every screen renders dates on the shop's clock, not the browser's. */
export const VENUE_TZ = 'Africa/Cairo'
