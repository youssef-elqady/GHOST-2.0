import assert from 'node:assert/strict'
import test from 'node:test'
import { attendanceCardVisible, type AttendanceCardDay } from '../lib/attendance-card.ts'

// Owner, 4 Dec 2026: the card appears from 8 in the evening while a shift is open, and with the shift if that opens later.
// The hour is decided on the server against the venue's clock; the screen reads `available` and adds nothing of its own.
const row = { workerId: 'w1' }
const day = (available: boolean, rows: unknown[] = [row]): AttendanceCardDay => ({ available, rows })

test('at 19:59 with a shift open the server says not available, so no card', () => {
  assert.equal(attendanceCardVisible(day(false)), false)
})

test('at 20:00 with a shift open the card appears', () => {
  assert.equal(attendanceCardVisible(day(true)), true)
})

test('at 23:00 it is still there, and it stays after the answer too', () => {
  assert.equal(attendanceCardVisible(day(true)), true)
  assert.equal(attendanceCardVisible({ ...day(true), unanswered: 0 }), true)
})

test('with no shift open there is nothing to answer, whatever the hour', () => {
  assert.equal(attendanceCardVisible(day(false)), false)
})

test('a shift that opens after the hour shows the card with the shift', () => {
  assert.equal(attendanceCardVisible(day(true)), true)
})

test('with nobody on a day rate there is no card even when it is available', () => {
  assert.equal(attendanceCardVisible(day(true, [])), false)
})

test('no data at all is no card', () => {
  assert.equal(attendanceCardVisible(null), false)
})
