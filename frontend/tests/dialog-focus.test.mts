import test from 'node:test'
import assert from 'node:assert/strict'
import { nextFocusIndex } from '../lib/dialog-focus.ts'

test('focus wraps forwards and backwards', () => {
  assert.equal(nextFocusIndex(3, 0, false), 1)
  assert.equal(nextFocusIndex(3, 2, false), 0)
  assert.equal(nextFocusIndex(3, 0, true), 2)
  assert.equal(nextFocusIndex(3, 2, true), 1)
})
test('focus outside the dialog goes to the first or last control', () => {
  assert.equal(nextFocusIndex(3, -1, false), 0)
  assert.equal(nextFocusIndex(3, -1, true), 2)
})
test('no controls gives -1', () => { assert.equal(nextFocusIndex(0, -1, false), -1) })
