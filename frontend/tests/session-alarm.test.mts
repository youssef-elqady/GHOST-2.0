import test from 'node:test'
import assert from 'node:assert/strict'
import { parseAlarmMinutes, loadPlans, dueAlarms, acknowledge, prune, remainingMs, formatRemaining, alarmMessage, ALARM_STORAGE_KEY } from '../lib/session-alarm.ts'
import { invoiceFlag } from '../lib/invoice-flags.ts'

const start = '2026-12-01T10:00:00Z'
const t = (min: number) => Date.parse(start) + min * 60_000

test('minutes parse strictly', () => {
  assert.equal(parseAlarmMinutes('60'), 60)
  assert.equal(parseAlarmMinutes('٩٠'), 90)
  for (const bad of ['', '0', '-5', '1.5', 'abc', '1441', '99999', ' ']) assert.equal(parseAlarmMinutes(bad), null)
  assert.equal(parseAlarmMinutes('1440'), 1440)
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
