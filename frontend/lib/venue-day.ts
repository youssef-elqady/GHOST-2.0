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
