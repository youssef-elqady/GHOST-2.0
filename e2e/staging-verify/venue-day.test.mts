/**
 * H1: the run's day is the venue's day.
 *
 * Eight cases, one per rule the window depends on. They are written against the app's own code (`lib/venue-day.ts`,
 * `lib/admin-format.ts`) rather than a copy of it, so a change in the product's day rule shows up here as a failure
 * instead of as a suite that quietly agrees with itself.
 *
 * What is proven here is the arithmetic and the wiring of the two instants. What is not - and cannot be, without the
 * stack - is that the API's business day and the payroll month come back as this same day at run time; that is stated
 * in the case it belongs to rather than pretended.
 */
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { dayEndInstant, dayStartInstant, isInDay, VENUE_TIMEZONE } from '../../frontend/lib/venue-day.ts'
import { formatDate, zonedMidnight } from '../../frontend/lib/admin-format.ts'
import { inWindow, venueMonth, venueToday, venueWindow, windowProblems } from '../staging/support/venue-window.mts'

const CAIRO = VENUE_TIMEZONE

test('1. the 15th of December starts at 2026-12-14T22:00:00Z', () => {
  assert.equal(dayStartInstant('2026-12-15'), '2026-12-14T22:00:00.000Z')
  assert.equal(venueWindow('2026-12-15').from, '2026-12-14T22:00:00.000Z')
  assert.equal(CAIRO, 'Africa/Cairo')
})

test('2. 2026-12-14T23:30:00Z belongs to the 15th in Cairo', () => {
  assert.equal(isInDay('2026-12-14T23:30:00Z', '2026-12-15'), true)
  assert.equal(inWindow('2026-12-14T23:30:00Z', venueWindow('2026-12-15').from, venueWindow('2026-12-15').to), true)
  // And not to the 14th: the instant is 01:30 on the 15th in Cairo, which is after the 14th has ended.
  assert.equal(isInDay('2026-12-14T23:30:00Z', '2026-12-14'), false)
})

test('3. the instant at from is inside the period', () => {
  const { from, to } = venueWindow('2026-12-15')
  assert.equal(inWindow(from, from, to), true)
  assert.equal(isInDay(from, '2026-12-15'), true)
})

test('4. the instant at to is outside the period', () => {
  const { from, to } = venueWindow('2026-12-15')
  assert.equal(inWindow(to, from, to), false)
  assert.equal(isInDay(to, '2026-12-15'), false)
  // One millisecond earlier is still inside: the end is excluded, not rounded.
  assert.equal(inWindow(new Date(Date.parse(to) - 1).toISOString(), from, to), true)
})

test('5. a month ends and the next begins on the same boundary', () => {
  const january = venueWindow('2026-01-31')
  const february = venueWindow('2026-02-01')
  assert.equal(january.to, february.from)
  assert.equal(january.to, '2026-01-31T22:00:00.000Z')
  assert.equal(february.to, '2026-02-01T22:00:00.000Z')
  // A short month, and a year boundary, are the same rule.
  assert.equal(venueWindow('2026-02-28').to, venueWindow('2026-03-01').from)
  assert.equal(venueWindow('2026-12-31').to, venueWindow('2027-01-01').from)
  assert.equal(venueWindow('2027-01-01').from, '2026-12-31T22:00:00.000Z')
})

test('6. the two change-over days in Cairo are 23 and 25 hours long', () => {
  const spring = venueWindow('2026-04-24')
  assert.equal(spring.from, '2026-04-23T22:00:00.000Z')
  assert.equal(spring.to, '2026-04-24T21:00:00.000Z')
  assert.equal((Date.parse(spring.to) - Date.parse(spring.from)) / 3_600_000, 23)

  const autumn = venueWindow('2026-10-29')
  assert.equal(autumn.from, '2026-10-28T21:00:00.000Z')
  assert.equal(autumn.to, '2026-10-29T22:00:00.000Z')
  assert.equal((Date.parse(autumn.to) - Date.parse(autumn.from)) / 3_600_000, 25)

  // A day either side of each change is a normal 24 hours, and the boundary still lands on a Cairo midnight.
  for (const day of ['2026-04-23', '2026-04-25', '2026-10-28', '2026-10-30']) {
    const w = venueWindow(day)
    assert.equal((Date.parse(w.to) - Date.parse(w.from)) / 3_600_000, 24, `${day} should be 24 hours`)
  }
  // The 30th of October starts where the 29th ended: the change-over does not leave a gap or an overlap.
  assert.equal(venueWindow('2026-10-29').to, venueWindow('2026-10-30').from)
  assert.equal(venueWindow('2026-04-24').to, venueWindow('2026-04-25').from)
})

test('7. the screen, the API, the database and the suite all name the same day', async () => {
  // The screens' period control turns a picked day into instants with zonedMidnight(d) and zonedMidnight(d + 1).
  const uiFrom = zonedMidnight(2026, 12, 15, CAIRO).toISOString()
  const uiTo = zonedMidnight(2026, 12, 15 + 1, CAIRO).toISOString()
  // The venue's own module, the suite's window and the screens must agree to the millisecond.
  assert.equal(uiFrom, dayStartInstant('2026-12-15'))
  assert.equal(uiTo, dayEndInstant('2026-12-15'))
  assert.equal(uiFrom, venueWindow('2026-12-15').from)
  assert.equal(uiTo, venueWindow('2026-12-15').to)
  assert.deepEqual(windowProblems(uiFrom, uiTo), [])

  // The API and the database are asked with those same two strings: the workflow writes them once and both read them.
  const workflow = readFileSync(new URL('../../.github/workflows/staging-acceptance.yml', import.meta.url), 'utf8')
  assert.match(workflow, /STAGING_FROM=\$venue_from/, 'the window must be published once, from the venue rule')
  assert.match(workflow, /STAGING_TO=\$venue_to/)
  const sqlStep = workflow.slice(workflow.indexOf('Read the money back from the database'), workflow.indexOf('Upload the evidence'))
  assert.match(sqlStep, /PaidAt >= '\$STAGING_FROM'/, 'the database is asked about the same window as the API')
  assert.match(sqlStep, /PaidAt < '\$STAGING_TO'/)
  assert.doesNotMatch(sqlStep, /GETDATE\(\)|SYSDATETIME\(\)|SYSDATETIMEOFFSET\(\)/, 'a server clock is not the venue day')
  // And the suite reads back exactly what the workflow published, refusing anything that is not one Cairo day.
  process.env.STAGING_FROM = '2026-12-15T00:00:00.000Z'
  process.env.STAGING_TO = '2026-12-16T00:00:00.000Z'
  await assert.rejects(
    async () => (await import('../staging/support/numbers.ts?window=guard')).window(),
    /not one Cairo day/,
    'a window that is not a Cairo day must stop the run, not be read as the day',
  )
  // The venue's own day is accepted unchanged.
  process.env.STAGING_FROM = venueWindow('2026-12-15').from
  process.env.STAGING_TO = venueWindow('2026-12-15').to
  const accepted = (await import('../staging/support/numbers.ts?window=ok')).window()
  assert.equal(accepted.from, venueWindow('2026-12-15').from)
  assert.equal(accepted.to, venueWindow('2026-12-15').to)
  delete process.env.STAGING_FROM
  delete process.env.STAGING_TO

  // The two dates the run itself derives - the business day it opens and the payroll month it asks about - are the
  // venue's, not UTC's. At 00:30 in Cairo the UTC date is still the day before, and on the last night of a month it is
  // still the previous month, which is the bug this case is about.
  assert.equal(venueToday(new Date('2026-12-14T23:30:00Z')), '2026-12-15')
  assert.equal(venueMonth(new Date('2026-12-14T23:30:00Z')), '2026-12-01')
  assert.equal(venueToday(new Date('2026-12-31T22:30:00Z')), '2027-01-01')
  assert.equal(venueMonth(new Date('2026-12-31T22:30:00Z')), '2027-01-01', 'the payroll month must not still be December')
  assert.equal(venueToday(new Date('2026-12-31T21:30:00Z')), '2026-12-31')

  // NOT verified here, and not claimed: that the API's business day and the payroll month come back as this same day
  // at run time. Both are server answers (GET /api/business-days/venue-today, the payroll month of the day), so they
  // need the running stack; the acceptance run records them and the report prints them.
})

test('8. the end date the user sees is the day they picked, not the day after', () => {
  // The picker shows the picked day; the end it sends is that day's own midnight, which is the next day's 00:00.
  assert.equal(venueWindow('2026-12-15').to, '2026-12-15T22:00:00.000Z')
  assert.equal(dayStartInstant('2026-12-16'), '2026-12-15T22:00:00.000Z')
  const shown = formatDate('2026-12-15', CAIRO, 'western')
  assert.match(shown, /15/, `the end date shown is ${shown}, which is not the 15th`)
  assert.doesNotMatch(shown, /16/)
  // A month end reads the same way: the label is the 31st while the query ends at the 1st's midnight.
  assert.match(formatDate('2026-01-31', CAIRO, 'western'), /31/)
  assert.equal(venueWindow('2026-01-31').to, '2026-01-31T22:00:00.000Z')
})
