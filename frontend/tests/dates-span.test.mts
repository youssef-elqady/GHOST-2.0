import test from 'node:test'
import assert from 'node:assert/strict'
import { dayInstant, formatDay, formatDayMonth, formatDayTime, formatMonth, VENUE_TZ } from '../lib/dates.ts'
import { formatHours, formatSpan, percentText } from '../lib/span.ts'

// lib/dates.ts exists because the product printed four shapes for one day and a numeric day/month pair
// reordered itself under bidi. These four pin the parts a future edit can quietly break: the day boundary on the
// venue clock, the month label built from a YYYY-MM string, the elapsed-time shapes, and the bidi mark on a percent.

test('a moment after venue midnight is the next day, and midday is never the day before', () => {
  // 22:30Z on 3 Dec is 00:30 on 4 Dec in Cairo. The whole reason this module exists is that the machine's own
  // clock and timezone must not decide which day a receipt shows.
  assert.equal(formatDay('2026-12-03T22:30:00Z', VENUE_TZ), '4 ديسمبر 2026')
  // 21:30Z on the 4th is 23:30 the same evening: same day, so the assertion above is not just "add a day".
  assert.equal(formatDay('2026-12-04T21:30:00Z', VENUE_TZ), '4 ديسمبر 2026')
  // A bare calendar day goes through dayInstant so a display formatter cannot land on the day before.
  assert.equal(dayInstant('2026-12-04'), '2026-12-04T12:00:00Z')
  assert.equal(formatDay(dayInstant('2026-12-04'), VENUE_TZ), '4 ديسمبر 2026')
  // Day and clock time together, on the venue clock.
  assert.equal(formatDayTime('2026-12-03T22:30:00Z', VENUE_TZ), '4 ديسمبر 2026، 12:30 ص')
  // A compact axis label keeps the day and drops the year.
  assert.equal(formatDayMonth('2026-12-03T22:30:00Z', VENUE_TZ), '4 ديسمبر')
  // Unreadable input is an em dash, never "Invalid Date" on a receipt.
  assert.equal(formatDay('not a date', VENUE_TZ), '—')
})

test('a month label is built from YYYY-MM and does not drift across a timezone', () => {
  assert.equal(formatMonth('2026-12'), 'ديسمبر 2026')
  assert.equal(formatMonth('2026-01'), 'يناير 2026')
  // Anything that is not a YYYY-MM comes back untouched rather than becoming a wrong month.
  assert.equal(formatMonth('2026'), '2026')
})

test('an elapsed length always carries its units, and seconds are kept under the hour', () => {
  assert.equal(formatSpan(0), '0 ث')
  assert.equal(formatSpan(45), '45 ث')
  assert.equal(formatSpan(3599), '59 د 59 ث')
  assert.equal(formatSpan(3600), '1 س')
  assert.equal(formatSpan(5 * 3600 + 12 * 60), '5 س 12 د')
  // The reports API sends decimal hours; one hour and a half is 90 minutes, not 1.5 of something.
  assert.equal(formatHours(1.5), '1 س 30 د')
  // Negative and non-finite input never reaches a screen as "-1 س" or "NaN".
  assert.equal(formatSpan(-5), '0 ث')
  assert.equal(formatSpan(Number.NaN), '0 ث')
})

test('a percentage carries a leading LRM so RTL cannot put the sign on the wrong side', () => {
  assert.equal(percentText(83.9), '\u200E83.9%')
  assert.equal(percentText(-12.34), '\u200E-12.3%')
  assert.equal(percentText(Number.NaN), '\u200E0.0%')
})
