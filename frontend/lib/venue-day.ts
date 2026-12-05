import { todayYmd, zonedMidnight } from './admin-format.ts'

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
 * A range is midnight to midnight on the VENUE clock. A single recorded date - a payment, an expense - is stored at NOON
 * of that day: noon sits safely inside the day, while midnight picked on a PC set to another zone can land on the day
 * before. Expenses and supplier payments used to send one each; they send noon now.
 */
/** An instant on the venue clock for a date and an hour of that date. Never the browser's own zone. */
function zonedInstant(ymd: string, hour: number, timezone: string): Date {
  const [y, m, d] = ymd.slice(0, 10).split('-').map(Number)
  if (!y || !m || !d) throw new Error(`Not a venue date: ${ymd}`)
  const base = zonedMidnight(y, m, d, timezone)
  return hour === 0 ? base : new Date(base.getTime() + hour * 3_600_000)
}

/**
 * Reviewer #2, 4 Dec 2026 (P3): these used the browser's own clock, so a PC set to another zone recorded a payment on the
 * wrong venue day. They are built on the venue zone (Africa/Cairo) now, whatever the machine is set to.
 */
export function dayStartInstant(ymd: string, timezone: string = VENUE_TIMEZONE): string {
  return zonedInstant(ymd, 0, timezone).toISOString()
}

export function dayEndInstant(ymd: string, timezone: string = VENUE_TIMEZONE): string {
  const [y, m, d] = ymd.slice(0, 10).split('-').map(Number)
  const next = new Date(Date.UTC(y, m - 1, d + 1))
  return dayStartInstant(`${next.getUTCFullYear()}-${String(next.getUTCMonth() + 1).padStart(2, '0')}-${String(next.getUTCDate()).padStart(2, '0')}`, timezone)
}

/** The instant recorded for a single date: noon of that day on the venue clock, so it sits inside the day in every zone. */
export function dayNoonInstant(ymd: string, timezone: string = VENUE_TIMEZONE): string {
  return zonedInstant(ymd, 12, timezone).toISOString()
}

/**
 * The instant to store for a single recorded date when the form's date is the venue's today.
 *
 * Noon of the current venue day is still in the future for the first twelve hours of that day: at 01:05 on the venue
 * clock an expense stamped at noon is dated eleven hours ahead, and any report whose window ends now misses money that
 * already left the drawer (suite 47580580011, 6 Dec 2026: zz-profit read 60 ج.م where the API said 97.5 ج.م, because
 * the reversal of a 37.5 expense was in the window and its original, stamped at noon of the day just started, was not).
 * A date already past keeps noon, so the record sits safely inside its own day whatever zone the PC is set to.
 */
export function recordedDayInstant(ymd: string, timezone: string = VENUE_TIMEZONE, now: Date = new Date()): string {
  const day = ymd.slice(0, 10)
  return day === todayYmd(timezone, now) ? now.toISOString() : dayNoonInstant(day, timezone)
}

/** True when the instant falls inside the venue day that starts at the venue's midnight of that date. */
export function isInDay(instant: string, ymd: string, timezone: string = VENUE_TIMEZONE): boolean {
  const t = Date.parse(instant)
  return t >= Date.parse(dayStartInstant(ymd, timezone)) && t < Date.parse(dayEndInstant(ymd, timezone))
}
