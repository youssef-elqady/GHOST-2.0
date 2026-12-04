import assert from 'node:assert/strict'
import test from 'node:test'
import { formatMoney } from '../lib/money.ts'

// Owner, 4 Dec 2026: a whole amount shows without the two zeros and a fraction keeps its two decimals. A staff screen
// must never print "12.5 ج.م".
test('a staff amount drops the zeros when it is whole and keeps two decimals when it is not', () => {
  assert.match(formatMoney(12.5), /12\.50/)
  assert.match(formatMoney(12), /^12 ج\.م$/)
  assert.match(formatMoney(0), /^0 ج\.م$/)
  assert.match(formatMoney(1234.567), /1[,٬]?234\.57/)
})
