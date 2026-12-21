import test from 'node:test'
import assert from 'node:assert/strict'
import { WARN_BEFORE_END_SECONDS, dismissWarning, dueWarnings, formatWarningClock, loadDismissals, secondsLeft } from '../lib/session-warning.ts'

const start = '2026-12-05T10:00:00Z'
const at = (min: number, sec = 0) => Date.parse(start) + min * 60_000 + sec * 1000
const session = (over: Partial<{ id: string; timeLimitMinutes: number | null; status: string; startedAt: string }> = {}) =>
  ({ id: 's1', startedAt: start, status: 'Active', timeLimitMinutes: 60, ...over })

test('time left is the limit minus the play time, and nothing for an untimed session', () => {
  assert.equal(secondsLeft(session(), at(55)), 300)
  assert.equal(secondsLeft(session(), at(61)), 0)
  assert.equal(secondsLeft(session({ timeLimitMinutes: null }), at(55)), null)
})

test('the warning shows inside the last five minutes only', () => {
  assert.equal(WARN_BEFORE_END_SECONDS, 300)
  assert.deepEqual(dueWarnings([session()], at(54, 59), {}), [])
  assert.deepEqual(dueWarnings([session()], at(55), {}), [{ sessionId: 's1', limitKey: '60', remainingSeconds: 300 }])
  assert.equal(dueWarnings([session()], at(59, 30), {}).length, 1)
  assert.deepEqual(dueWarnings([session()], at(60), {}), [])
  assert.deepEqual(dueWarnings([session({ status: 'Completed' })], at(58), {}), [])
  assert.deepEqual(dueWarnings([session({ timeLimitMinutes: null })], at(58), {}), [])
})

test('answering "هيخلص ويقوم" silences that warning for that limit only', () => {
  const dismissed = dismissWarning({}, 's1', '60')
  assert.deepEqual(dueWarnings([session()], at(58), dismissed), [])
  // An extension moves the limit, so the warning is gone until five minutes before the new limit, then shows again.
  const extended = session({ timeLimitMinutes: 90 })
  assert.deepEqual(dueWarnings([extended], at(58), dismissed), [])
  assert.equal(dueWarnings([extended], at(86), dismissed).length, 1)
})

test('storage never throws and drops junk', () => {
  const store = (v: string | null) => ({ getItem: () => v })
  assert.deepEqual(loadDismissals(store(null)), {})
  assert.deepEqual(loadDismissals(store('nope')), {})
  assert.deepEqual(loadDismissals(store('{"a":"not a date","b":"2026-12-05T11:00:00Z"}')), { b: '2026-12-05T11:00:00Z' })
})

test('the remaining time reads as a clock', () => {
  assert.equal(formatWarningClock(300), '5:00')
  assert.equal(formatWarningClock(252), '4:12')
  assert.equal(formatWarningClock(3725), '1:02:05')
})
