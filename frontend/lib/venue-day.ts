import { zonedMidnight } from './admin-format.ts'
import { getCurrentBusinessDay, getVenueToday } from './ghost-api.ts'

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

/**
 * The server's current money day: the open business day when there is one, the venue's calendar date otherwise.
 * `openedAt` is when that day actually started (the first shift), which is what the money windows need - a shift
 * opened at 20:00 belongs to its business day until it closes, even after midnight.
 */
export async function currentMoneyDay(token: string): Promise<{ date: string; openedAt: string | null }> {
  const [day, venue] = await Promise.all([getCurrentBusinessDay(token), getVenueToday(token)])
  return { date: listDayDate(day?.businessDate, venue.date), openedAt: day?.openedAt ?? null }
}

/** The instant whose venue wall clock reads the given calendar day and time (day may overflow, e.g. d - 1). */
function instantOfVenueWallTime(y: number, m: number, d: number, hour: number, minute: number, second: number, timezone: string): Date {
  const guess = Date.UTC(y, m - 1, d, hour, minute, second)
  const offsetAt = (t: number) => {
    const p = new Intl.DateTimeFormat('en-US', { timeZone: timezone, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric' }).formatToParts(new Date(t))
    const g = (k: string) => Number(p.find((x) => x.type === k)?.value)
    return Date.UTC(g('year'), g('month') - 1, g('day'), g('hour'), g('minute'), g('second')) - t
  }
  const first = guess - offsetAt(guess)
  return new Date(guess - offsetAt(first))
}

/**
 * Move an instant by whole calendar days on the venue clock, keeping its wall-clock time. Subtracting 24 hours is not
 * the same thing: across a daylight-saving switch a day is 23 or 25 hours, so `- 86_400_000` lands an hour off.
 */
export function addVenueDays(at: Date, days: number, timezone: string = VENUE_TIMEZONE): Date {
  const p = new Intl.DateTimeFormat('en-US', { timeZone: timezone, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric' }).formatToParts(at)
  const g = (k: string) => Number(p.find((x) => x.type === k)?.value)
  return instantOfVenueWallTime(g('year'), g('month'), g('day') + days, g('hour'), g('minute'), g('second'), timezone)
}

/**
 * The [from, to) instants of the current money day, plus the day before it, for the money screens.
 * The day runs from the business day's own start to now, so a sale at 00:30 during a shift that opened at 20:00
 * sits in the day the shift opened in - not in the next calendar day. With no business day open the day starts at
 * the venue's midnight. "The day before" starts the previous calendar day at the same wall-clock time the day opened
 * (the previous late shift), counted in calendar days so a daylight-saving switch does not shift it by an hour.
 */
export function moneyDayWindow(
  day: { date: string; openedAt: string | null },
  now: Date = new Date(),
  slackMs = 3_600_000,
  timezone: string = VENUE_TIMEZONE,
) {
  const from = day.openedAt ? new Date(day.openedAt) : venueDayStart(day.date, timezone)
  const to = new Date(now.getTime() + slackMs)
  const previousFrom = addVenueDays(from, -1, timezone)
  return { from, to, previousFrom, previousTo: from }
}
