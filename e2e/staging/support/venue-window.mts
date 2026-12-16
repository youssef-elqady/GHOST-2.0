/**
 * The run's day, from one place.
 *
 * The venue runs on the Cairo clock, so the day a staging run accepts is Cairo's day: from midnight in Cairo to the
 * next midnight in Cairo, the end excluded. This module does not re-derive that rule - it imports the venue's own
 * `lib/venue-day.ts`, the same code the screens use to turn a picked day into the two instants the API is asked about.
 * One rule, one implementation, so a suite that agrees with itself cannot disagree with the app.
 *
 * The shell used to compute the window with `TZ=Africa/Cairo date -d 'today 00:00' -u`, which reads the wall time as
 * UTC and returns a UTC midnight: a day that starts two hours before the venue's and, on the two change-over days of
 * the year, is not even the same length. That is why the boundary is computed here and nowhere else.
 */
import { dayEndInstant, dayStartInstant, VENUE_TIMEZONE } from '../../../frontend/lib/venue-day.ts'

/** The venue's calendar date for an instant, as YYYY-MM-DD, whatever zone the machine is set to. */
export function venueToday(now: Date = new Date(), timezone: string = VENUE_TIMEZONE): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: timezone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now)
}

/** The first day of the venue's month for an instant, as YYYY-MM-DD - the payroll month, not UTC's. */
export function venueMonth(now: Date = new Date(), timezone: string = VENUE_TIMEZONE): string {
  return `${venueToday(now, timezone).slice(0, 7)}-01`
}

/** The two instants of a venue day: midnight to midnight in Cairo, the end excluded. */
export function venueWindow(day: string = venueToday()): { day: string; from: string; to: string } {
  return { day, from: dayStartInstant(day), to: dayEndInstant(day) }
}

/**
 * Is this pair of instants exactly one venue day? The window the workflow publishes must be, and the suite checks it
 * rather than trusting it: a window that is off by two hours is a window that reads a different day's money.
 *
 * The day itself is not required to be today - a run started at 23:58 Cairo and finishing after midnight is still
 * accepting the day it started on - but the two instants must be one Cairo day, end excluded.
 */
export function windowProblems(from: string, to: string): string[] {
  const problems: string[] = []
  const start = Date.parse(from)
  const end = Date.parse(to)
  if (!Number.isFinite(start)) problems.push(`from is not an instant: ${JSON.stringify(from)}`)
  if (!Number.isFinite(end)) problems.push(`to is not an instant: ${JSON.stringify(to)}`)
  if (problems.length > 0) return problems
  if (end <= start) {
    problems.push(`the window ends before it starts: ${from} .. ${to}`)
    return problems
  }
  // The day is whichever venue day the start belongs to; both ends must be that day's own midnights.
  const day = venueToday(new Date(start))
  const expected = venueWindow(day)
  if (Date.parse(expected.from) !== start) problems.push(`from is ${from}, but ${day} starts at ${expected.from} in Cairo`)
  if (Date.parse(expected.to) !== end) problems.push(`to is ${to}, but ${day} ends at ${expected.to} in Cairo`)
  return problems
}

/** The API's own rule, in one place: a period is [from, to). */
export function inWindow(instant: string, from: string, to: string): boolean {
  const t = Date.parse(instant)
  return t >= Date.parse(from) && t < Date.parse(to)
}

// Run as a script, it prints the day it computed: the workflow reads these three lines instead of doing date arithmetic
// in the shell, which is how the window came out as UTC midnight in the first place.
if (process.argv[1]?.endsWith('venue-window.mts')) {
  const index = process.argv.indexOf('--day')
  const day = index >= 0 && process.argv[index + 1] !== undefined ? process.argv[index + 1] : venueToday()
  const window = venueWindow(day)
  console.log(`day=${window.day}`)
  console.log(`from=${window.from}`)
  console.log(`to=${window.to}`)
}
