import { test } from 'node:test'
import assert from 'node:assert/strict'
import { sumMoney } from '../lib/money-sum.ts'

test('empty sum is zero', () => {
  assert.equal(sumMoney([]), 0)
})

test('adding tenths never drifts', () => {
  // The float result of 10.1 + 20.2 + 30.3 is 60.599999999999994.
  assert.equal(sumMoney([10.1, 20.2, 30.3]), 60.6)
})

test('many small receipts add up exactly', () => {
  const rows = Array.from({ length: 100 }, () => 19.95)
  assert.equal(sumMoney(rows), 1995)
})

test('negatives (refunds, reversals) stay exact', () => {
  assert.equal(sumMoney([100.1, -50.05, -0.05]), 50)
})

test('whole pounds pass through unchanged', () => {
  assert.equal(sumMoney([60, 20, 7]), 87)
})

test('a lone awkward price keeps its two decimals', () => {
  assert.equal(sumMoney([12.75]), 12.75)
})
