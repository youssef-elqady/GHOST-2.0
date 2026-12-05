import assert from 'node:assert/strict'
import test from 'node:test'
import { dayNoonInstant, isInDay, recordedDayInstant } from '../lib/venue-day.ts'

// Suite 47580580011, 6 Dec 2026: zz-profit read 60 ج.م where the API said 97.5 ج.م. The reversal of a 37.5 expense
// was inside the window and its original was not, because an expense recorded at 01:05 on the venue clock was stamped
// at NOON of the venue day that had just started - eleven hours in the future, outside every window that ends now.
// Rule: a date recorded as the venue's today is stamped at the moment it is recorded; any other date keeps noon.
const TZ = 'Africa/Cairo'
const JUST_AFTER_MIDNIGHT = new Date('2026-12-05T23:05:00.000Z') // 01:05 on 6 Dec, venue clock

test('a date recorded as the venue today is stamped at the moment it is recorded, never at noon of that day', () => {
  const stamp = recordedDayInstant('2026-12-06', TZ, JUST_AFTER_MIDNIGHT)
  assert.equal(stamp, JUST_AFTER_MIDNIGHT.toISOString())
  assert.notEqual(stamp, dayNoonInstant('2026-12-06', TZ))
  assert.ok(Date.parse(stamp) <= JUST_AFTER_MIDNIGHT.getTime(), 'a stamp is never in the future')
})

test('the same instant is read back as the venue day it was recorded on', () => {
  assert.equal(isInDay(recordedDayInstant('2026-12-06', TZ, JUST_AFTER_MIDNIGHT), '2026-12-06', TZ), true)
})

test('a past date keeps noon of that venue day, so it sits inside its own day in any zone', () => {
  assert.equal(recordedDayInstant('2026-12-01', TZ, JUST_AFTER_MIDNIGHT), '2026-12-01T10:00:00.000Z')
  assert.equal(isInDay(recordedDayInstant('2026-12-01', TZ, JUST_AFTER_MIDNIGHT), '2026-12-01', TZ), true)
})

test('a future date keeps noon too: a bill dated ahead is not pulled back to now', () => {
  assert.equal(recordedDayInstant('2026-12-20', TZ, JUST_AFTER_MIDNIGHT), '2026-12-20T10:00:00.000Z')
})
