import test from 'node:test'
import assert from 'node:assert/strict'
import { parseAlarmMinutes, loadPlans, dueAlarms, acknowledge, prune, remainingMs, formatRemaining, alarmMessage, ALARM_STORAGE_KEY } from '../lib/session-alarm.ts'
import { invoiceFlag } from '../lib/invoice-flags.ts'

const start = '2026-12-01T10:00:00Z'
const t = (min: number) => Date.parse(start) + min * 60_000

// The session limit is one rule everywhere (reviewer #2, 4 Dec 2026): 5..720 whole minutes. The screen used to accept
// 1..1440 here while the server only applies a limit for 5..720, so "3" started a session that never counted down.
test('minutes parse strictly, 5 to 720', () => {
  assert.equal(parseAlarmMinutes('5'), 5)
  assert.equal(parseAlarmMinutes('60'), 60)
  assert.equal(parseAlarmMinutes('٩٠'), 90)
  assert.equal(parseAlarmMinutes('720'), 720)
  for (const bad of ['', '0', '3', '4', '721', '1440', '-5', '1.5', 'abc', '99999', ' ']) assert.equal(parseAlarmMinutes(bad), null)
})
test('alarm is due exactly at the end, once, and only while active', () => {
  const plans = { s1: { minutes: 60, deviceName: 'PS5', acknowledged: false } }
  const s = [{ id: 's1', startedAt: start, status: 'Active' }]
  assert.deepEqual(dueAlarms(plans, s, t(59)), [])
  assert.deepEqual(dueAlarms(plans, s, t(60)), ['s1'])
  assert.deepEqual(dueAlarms(acknowledge(plans, ['s1']), s, t(90)), [])
  assert.deepEqual(dueAlarms(plans, [{ ...s[0], status: 'Completed' }], t(90)), [])
  assert.deepEqual(dueAlarms(plans, [{ ...s[0], startedAt: 'garbage' }], t(90)), [])
  assert.deepEqual(dueAlarms({}, s, t(90)), [])
})
test('corrupt or hostile storage never throws and drops bad entries', () => {
  const store = (v: string | null) => ({ getItem: (k: string) => (k === ALARM_STORAGE_KEY ? v : null) })
  assert.deepEqual(loadPlans(store(null)), {})
  assert.deepEqual(loadPlans(store('not json')), {})
  assert.deepEqual(loadPlans(store('[1,2]')), {})
  assert.deepEqual(loadPlans(store('{"a":{"minutes":0,"deviceName":"x"},"b":{"minutes":30,"deviceName":"X"}}')), { b: { minutes: 30, deviceName: 'X', acknowledged: false } })
})
test('prune keeps only active sessions; remaining and text', () => {
  const old = { a: { minutes: 5, deviceName: 'x', acknowledged: false, createdAt: 0 }, b: { minutes: 5, deviceName: 'y', acknowledged: false, createdAt: 0 } }
  assert.deepEqual(Object.keys(prune(old, ['b'], 20 * 60_000)), ['b'])
  assert.deepEqual(Object.keys(prune({ ...old, a: { ...old.a, createdAt: 15 * 60_000 } }, ['b'], 20 * 60_000)).sort(), ['a', 'b'])
  assert.equal(remainingMs(start, 60, t(70)), 0)
  assert.equal(remainingMs(start, 60, t(30)), 30 * 60_000)
  assert.equal(remainingMs('bad', 60, t(30)), null)
  assert.equal(formatRemaining(61_000), '01:01')
  assert.equal(formatRemaining(3_661_000), '1:01:01')
  assert.equal(alarmMessage('PS5-1'), 'جهاز PS5-1: خلص الوقت الذي حددته')
  assert.equal(alarmMessage('جهاز 2'), 'جهاز 2: خلص الوقت الذي حددته')
})
test('invoice flags: debt beats discount, closed invoices are not flagged', () => {
  assert.equal(invoiceFlag({ status: 'Paid', debtAmount: 10, discountAmount: 5 }), 'debt')
  assert.equal(invoiceFlag({ status: 'Paid', discountAmount: 5 }), 'discount')
  assert.equal(invoiceFlag({ status: 'Paid' }), null)
  assert.equal(invoiceFlag({ status: 'Refunded', debtAmount: 10 }), null)
})

// Item 8 (owner, 21 Dec 2026): the siren follows the player's play time, because a pause extends a timed session's
// limit. A paused session must not ring while it still has play time left, and a session that has played its time must
// ring even when the wall clock says less (a session that was paused and resumed).
const nowMs = Date.parse('2026-12-20T12:00:00Z')
const playPlans = { s1: { minutes: 30, deviceName: 'Room 1', acknowledged: false } }
const playSession = (startedAt: string, billableSeconds: number) =>
  [{ id: 's1', startedAt, status: 'Active', billableSeconds }] as unknown as SessionLike[]

test('the siren rings when the play time is used up, whatever the wall clock says', () => {
  const justStarted = playSession(new Date(nowMs - 1_000).toISOString(), 30 * 60)
  assert.deepEqual(dueAlarms(playPlans, justStarted, nowMs), ['s1'])
})

test('a paused session does not ring while it still has play time left', () => {
  const threeHoursOfWallClock = playSession(new Date(nowMs - 3 * 60 * 60_000).toISOString(), 20 * 60)
  assert.deepEqual(dueAlarms(playPlans, threeHoursOfWallClock, nowMs), [])
})
