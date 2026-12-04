import assert from 'node:assert/strict'
import test from 'node:test'
import { showsAttendanceCard } from '../lib/staff-attendance-placement.ts'

// The card is pinned on the staff home screen and on every other tab, and it is not on the till screen.
test('the attendance card is not on the till tab', () => {
  assert.equal(showsAttendanceCard('products'), false)
})

test('the attendance card is on the home screen and on the other staff tabs', () => {
  for (const tab of ['overview', 'devices', 'intake', 'payments', 'debts', 'history']) {
    assert.equal(showsAttendanceCard(tab), true, tab)
  }
})
