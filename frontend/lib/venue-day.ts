import { zonedMidnight } from './admin-format.ts'

/**
 * The venue's day on the one Cairo clock. The date itself comes from the server (GET /api/business-days/venue-today);
 * this module only turns that date into instants, so a PC whose OS timezone is not Cairo still asks for the day the
 * venue is actually in. Never build the boundary from `new Date()` plus `setHours(0,0,0,0)`: that is the machine's
 * midnight, and it moves with whatever timezone the computer happens to be set to.
 */
export const VENUE_TIMEZONE = 'Africa/Cairo'

/** The instant the given venue date (YYYY-MM-DD, as the server sends it) starts, on the venue clock. */
export function venueDayStart(venueDate: string, timezone: string = VENUE_TIMEZONE): Date {
  const [y, m, d] = venueDate.slice(0, 10).split('-').map(Number)
  if (!y || !m || !d) throw new Error(`Not a venue date: ${venueDate}`)
  return zonedMidnight(y, m, d, timezone)
}

/** The ISO range a "today" list asks the API for: from the venue day's start to now, with a little slack for clock skew. */
export function venueDayRange(venueDate: string, now: Date = new Date(), slackMs = 3_600_000, timezone: string = VENUE_TIMEZONE): { from: string; to: string } {
  return { from: venueDayStart(venueDate, timezone).toISOString(), to: new Date(now.getTime() + slackMs).toISOString() }
}

/**
 * Which date a "today" list should use. The business day wins when one is open: shifts run late, and a drink taken
 * at 00:30 during a shift that opened at 20:00 belongs to that shift's day, the same unit collections, reconciliation
 * and the shift's own totals use. With no business day open, the venue's calendar date is the only day there is.
 */
export function listDayDate(businessDay: string | null | undefined, venueToday: string): string {
  return (businessDay ?? venueToday).slice(0, 10)
}

/*
 * One rule for turning a picked date into the instant the server stores (reviewer #2, 4 Dec 2026).
 *
 * A range is midnight to midnight on the machine's clock, which on the till PC is the venue's clock.
 * A single recorded date - a payment, an expense - is stored at NOON of that day, not at midnight: noon sits safely inside
 * the day whichever side of a zone boundary the browser happens to be on, while a midnight picked on a PC set to another
 * zone can land on the day before. Expenses and supplier payments used to send one each; they send noon now.
 */
export function dayStartInstant(ymd: string): string {
  return new Date(`${ymd}T00:00:00`).toISOString()
}

export function dayEndInstant(ymd: string): string {
  const next = new Date(`${ymd}T00:00:00`)
  next.setDate(next.getDate() + 1)
  return next.toISOString()
}

/** The instant recorded for a single date: noon of that day, on the browser's clock. */
export function dayNoonInstant(ymd: string): string {
  return new Date(`${ymd}T12:00:00`).toISOString()
}

/** True when the instant falls inside the venue day that starts at `dayStart` (midnight local of that date). */
export function isInDay(instant: string, ymd: string): boolean {
  const t = Date.parse(instant)
  return t >= Date.parse(dayStartInstant(ymd)) && t < Date.parse(dayEndInstant(ymd))
}
