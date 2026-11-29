import test from 'node:test'
import assert from 'node:assert/strict'
import { changeFor } from '../lib/change.ts'

test('empty or invalid input shows nothing', () => {
  assert.deepEqual(changeFor('', 70), { kind: 'empty' })
  assert.deepEqual(changeFor('  ', 70), { kind: 'empty' })
  assert.deepEqual(changeFor('abc', 70), { kind: 'empty' })
  assert.deepEqual(changeFor('-5', 70), { kind: 'empty' })
})
test('received above the total gives the change', () => {
  assert.deepEqual(changeFor('200', 153), { kind: 'change', amount: 47 })
  assert.deepEqual(changeFor('153', 153), { kind: 'change', amount: 0 })
})
test('received below the total gives the amount still due', () => {
  assert.deepEqual(changeFor('100', 153), { kind: 'short', amount: 53 })
})
test('decimals do not drift and Arabic digits work', () => {
  assert.deepEqual(changeFor('0.3', 0.1), { kind: 'change', amount: 0.2 })
  assert.deepEqual(changeFor('٢٠٠', 153), { kind: 'change', amount: 47 })
})
