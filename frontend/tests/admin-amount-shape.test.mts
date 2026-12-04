import assert from 'node:assert/strict'
import test from 'node:test'
import { formatCurrency } from '../lib/admin-format.ts'

// Owner, 4 Dec 2026: a whole amount shows without the two zeros (100 ج.م) and a fraction keeps its two decimals
// (12.50 ج.م). Calculation stays at two decimals everywhere; this is display only.
test('an admin amount drops the zeros when it is whole and keeps two decimals when it is not', () => {
  assert.equal(formatCurrency(100), '100 ج.م')
  assert.equal(formatCurrency(25), '25 ج.م')
  assert.equal(formatCurrency(0), '0 ج.م')
  assert.equal(formatCurrency(12.5), '12.50 ج.م')
  assert.equal(formatCurrency(1234.5), '1,234.50 ج.م')
})
