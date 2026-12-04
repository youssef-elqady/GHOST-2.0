import { test } from 'node:test'
import assert from 'node:assert/strict'
import { openShiftNote } from '../lib/work-hours.ts'

// Owner, 4 Dec 2026: a shift stays open with no cap and no auto-close, so time and pay keep accruing and the admin must
// see it on the money screen. The line is display only; these tests fix its wording and when it appears.

test('no open shift, no line', () => {
  assert.equal(openShiftNote(false, '2026-12-04T11:00:00Z', () => '1:00 م'), null)
  assert.equal(openShiftNote(undefined, undefined, () => '1:00 م'), null)
})

test('an open shift says since when, and that the money is still growing', () => {
  assert.equal(
    openShiftNote(true, '2026-12-04T11:00:00Z', () => '1:00 م'),
    'شيفت جاري من 1:00 م، والساعات والمستحق بيزيدوا لحد ما الشيفت يتقفل',
  )
})

test('an open shift without a start time still says the money is growing', () => {
  assert.equal(
    openShiftNote(true, null, () => '1:00 م'),
    'شيفت جاري، والساعات والمستحق بيزيدوا لحد ما الشيفت يتقفل',
  )
})
