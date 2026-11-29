import test from 'node:test'
import assert from 'node:assert/strict'
import { formatDuration, hoursByStaff, shiftMs } from '../lib/work-hours.ts'

const now = Date.parse('2026-11-29T20:00:00Z')

test('closed shift is open-to-close; open shift counts to now', () => {
  assert.equal(shiftMs({ openedAt: '2026-11-29T10:00:00Z', closedAt: '2026-11-29T15:30:00Z' }, now), 5.5 * 3600000)
  assert.equal(shiftMs({ openedAt: '2026-11-29T18:00:00Z', closedAt: null }, now), 2 * 3600000)
})
test('never negative and bad dates give zero', () => {
  assert.equal(shiftMs({ openedAt: '2026-11-29T21:00:00Z', closedAt: null }, now), 0)
  assert.equal(shiftMs({ openedAt: 'x', closedAt: null }, now), 0)
})
test('duration text', () => {
  assert.equal(formatDuration(5 * 3600000 + 20 * 60000), '5 س 20 د')
  assert.equal(formatDuration(2 * 3600000), '2 س')
  assert.equal(formatDuration(40 * 60000), '40 د')
  assert.equal(formatDuration(30000), 'أقل من دقيقة')
})
test('totals per employee, flags a running shift, most hours first', () => {
  const rows = hoursByStaff([
    { staffUserId: 'a', staffName: 'علي', openedAt: '2026-11-28T10:00:00Z', closedAt: '2026-11-28T14:00:00Z' },
    { staffUserId: 'b', staffName: 'سارة', openedAt: '2026-11-29T10:00:00Z', closedAt: '2026-11-29T18:00:00Z' },
    { staffUserId: 'a', staffName: 'علي', openedAt: '2026-11-29T19:00:00Z', closedAt: null },
  ], now)
  assert.deepEqual(rows.map((r) => [r.staffUserId, r.shifts, r.ms / 3600000, r.hasOpenShift]), [['b', 1, 8, false], ['a', 2, 5, true]])
})
