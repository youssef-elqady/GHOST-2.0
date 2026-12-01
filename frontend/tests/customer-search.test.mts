import test from 'node:test'
import assert from 'node:assert/strict'
import { foldName, filterCustomers } from '../lib/customer-search.ts'

test('foldName merges alef/yaa/taa-marbuta variants and spacing', () => {
  assert.equal(foldName('  أحمد   علي '), foldName('احمد علي'))
  assert.equal(foldName('فاطمة'), foldName('فاطمه'))
  assert.equal(foldName('مصطفى'), foldName('مصطفي'))
})
test('foldName ignores diacritics and case', () => {
  assert.equal(foldName('مُحَمَّد'), 'محمد')
  assert.equal(foldName('ALI'), 'ali')
})
test('filterCustomers returns all for blank query and matches substrings', () => {
  const l = [{ name: 'أحمد سمير' }, { name: 'منى' }]
  assert.equal(filterCustomers(l, '  ').length, 2)
  assert.deepEqual(filterCustomers(l, 'احمد'), [l[0]])
  assert.deepEqual(filterCustomers(l, 'zzz'), [])
})
