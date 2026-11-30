import test from 'node:test'
import assert from 'node:assert/strict'
import { zonedMidnight, zonedYmd } from '../lib/admin-format.ts'

test('midnight in Cairo is 22:00 UTC the day before in winter (UTC+2)', () => {
  assert.equal(zonedMidnight(2026, 11, 30, 'Africa/Cairo').toISOString(), '2026-11-29T22:00:00.000Z')
})
test('midnight in Cairo is 21:00 UTC the day before in summer (UTC+3)', () => {
  assert.equal(zonedMidnight(2026, 7, 1, 'Africa/Cairo').toISOString(), '2026-06-30T21:00:00.000Z')
})
test('day overflow rolls into the next month', () => {
  assert.equal(zonedMidnight(2026, 11, 31, 'Africa/Cairo').toISOString(), '2026-11-30T22:00:00.000Z')
})
test('the Cairo day at 23:30 UTC is already the next day', () => {
  assert.deepEqual(zonedYmd(new Date('2026-11-30T23:30:00Z'), 'Africa/Cairo'), { y: 2026, m: 12, d: 1 })
})
