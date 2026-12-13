import { test } from 'node:test'
import assert from 'node:assert/strict'
import { rangeFor, isValidRange, PERIOD_PRESETS, DRAWER_FIGURE_MODE } from '../lib/period.ts'

// Owner, 13 Dec 2026: today, last week, the current month, and a custom range; the screen opens on today.
test('the presets read as whole calendar days around today', () => {
  const today = '2026-12-13'
  assert.deepEqual(rangeFor('today', today), { from: '2026-12-13', to: '2026-12-13' })
  assert.deepEqual(rangeFor('last-week', today), { from: '2026-12-07', to: '2026-12-13' })
  assert.deepEqual(rangeFor('month', today), { from: '2026-12-01', to: '2026-12-13' })
})

test('a preset that crosses a month boundary keeps counting calendar days', () => {
  assert.deepEqual(rangeFor('last-week', '2026-01-03'), { from: '2025-12-28', to: '2026-01-03' })
  assert.deepEqual(rangeFor('month', '2026-03-31'), { from: '2026-03-01', to: '2026-03-31' })
})

test('a leap day is a day like any other', () => {
  assert.deepEqual(rangeFor('today', '2028-02-29'), { from: '2028-02-29', to: '2028-02-29' })
  assert.deepEqual(rangeFor('last-week', '2028-03-02'), { from: '2028-02-25', to: '2028-03-02' })
})

test('the control offers the four presets in his order', () => {
  assert.deepEqual(PERIOD_PRESETS.map((p) => p.label), ['اليوم', 'آخر أسبوع', 'الشهر الحالي', 'فترة مخصصة'])
})

test('a range that ends before it starts is refused, and the drawer figure has one switch', () => {
  assert.equal(isValidRange({ from: '2026-12-13', to: '2026-12-13' }), true)
  assert.equal(isValidRange({ from: '2026-12-13', to: '2026-12-12' }), false)
  assert.equal(isValidRange({ from: '', to: '2026-12-12' }), false)
  assert.ok(DRAWER_FIGURE_MODE === 'live' || DRAWER_FIGURE_MODE === 'collected')
})
