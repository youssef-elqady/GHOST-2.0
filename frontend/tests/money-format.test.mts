import assert from 'node:assert/strict'
import test from 'node:test'
import { formatMoney } from '../lib/money.ts'

// His standing rule: amounts are shown with two decimals. A staff screen must never print "12.5 ج.م".
test('an amount always shows two decimals on staff screens', () => {
  assert.match(formatMoney(12.5), /12\.50/)
  assert.match(formatMoney(12), /12\.00/)
  assert.match(formatMoney(0), /0\.00/)
  assert.match(formatMoney(1234.567), /1[,٬]?234\.57/)
})
