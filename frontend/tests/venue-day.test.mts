import { test } from 'node:test'
import assert from 'node:assert/strict'
import { dayEndInstant, dayNoonInstant, dayStartInstant, isInDay } from '../lib/venue-day.ts'

// Reviewer #2, 4 Dec 2026: expenses sent local midnight, supplier payments sent local noon for the same "payment day".
// One rule now: a range is midnight to midnight, a recorded single date is noon, and both must land inside the same day.

test('a payment recorded at noon of a date falls inside that date', () => {
  assert.equal(isInDay(dayNoonInstant('2026-12-04'), '2026-12-04'), true)
  assert.equal(isInDay(dayNoonInstant('2026-12-04'), '2026-12-03'), false)
  assert.equal(isInDay(dayNoonInstant('2026-12-04'), '2026-12-05'), false)
})

test('a range is midnight to the next midnight and is half open', () => {
  assert.equal(isInDay(dayStartInstant('2026-12-04'), '2026-12-04'), true)
  assert.equal(isInDay(dayEndInstant('2026-12-04'), '2026-12-04'), false)
  assert.equal(isInDay(dayEndInstant('2026-12-04'), '2026-12-05'), true)
})

test('noon keeps the day even when the clock is twelve hours away from the venue', () => {
  // A browser in another zone still records the picked date on the picked venue day, which midnight would not guarantee.
  const instant = dayNoonInstant('2026-12-04')
  const hoursFromVenueMidnight = (Date.parse(instant) - Date.parse(dayStartInstant('2026-12-04'))) / 3_600_000
  assert.equal(hoursFromVenueMidnight, 12)
})

test('a PC set to another zone still records the venue day', () => {
  // Reviewer #2, 4 Dec 2026 (P3): these instants were built from the browser's own clock, so a PC in another zone could
  // record a payment on the wrong venue day. Node reads process.env.TZ at runtime, so this really is another zone.
  const original = process.env.TZ
  try {
    process.env.TZ = 'America/Los_Angeles'
    assert.equal(dayNoonInstant('2026-12-04'), '2026-12-04T10:00:00.000Z') // noon in Cairo (UTC+2 in December)
    assert.equal(dayStartInstant('2026-12-04'), '2026-12-03T22:00:00.000Z')
    assert.equal(isInDay('2026-12-04T10:00:00.000Z', '2026-12-04'), true)
    process.env.TZ = 'Asia/Tokyo'
    assert.equal(dayNoonInstant('2026-12-04'), '2026-12-04T10:00:00.000Z')
  } finally {
    if (original === undefined) delete process.env.TZ
    else process.env.TZ = original
  }
})
