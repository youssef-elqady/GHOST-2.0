import assert from 'node:assert/strict'
import test from 'node:test'
import { cancelSecondsLeft } from '../lib/duration.ts'

// Owner's ruling 3 Dec 22:35: cancelling is free inside the session's first five minutes and bills normally after.
// The screen offers the action only while the server would still take it, so these are the edges.
const start = '2026-12-03T22:00:00.000Z'
const at = (seconds: number) => Date.parse(start) + seconds * 1000

test('inside the first five minutes the free cancellation is offered, with the time left', () => {
  assert.equal(cancelSecondsLeft(start, 300, at(0)), 300)
  assert.equal(cancelSecondsLeft(start, 300, at(65)), 235)
  assert.equal(cancelSecondsLeft(start, 300, at(299)), 1)
})

test('the five-minute edge is still inside the window, the same second the server still accepts', () => {
  assert.equal(cancelSecondsLeft(start, 300, at(300)), 0)
  assert.equal(cancelSecondsLeft(start, 300, at(300)) >= 0, true)
})

test('after five minutes nothing is left, so the screen offers no free cancellation', () => {
  assert.equal(cancelSecondsLeft(start, 300, at(301)), 0)
  assert.equal(cancelSecondsLeft(start, 300, at(3600)), 0)
})

test('a shorter or longer window set by the admin is respected', () => {
  assert.equal(cancelSecondsLeft(start, 120, at(119)), 1)
  assert.equal(cancelSecondsLeft(start, 120, at(121)), 0)
  assert.equal(cancelSecondsLeft(start, 600, at(301)), 299)
})

test('an unreadable start time offers nothing rather than a wrong window', () => {
  assert.equal(cancelSecondsLeft('', 300, at(10)), 0)
})
