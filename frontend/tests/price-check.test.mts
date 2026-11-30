import { test } from 'node:test'
import assert from 'node:assert/strict'
import { findPriceDrift } from '../lib/price-check.ts'

test('unchanged prices and all products present: no drift', () => {
  const cart = [{ id: '1', name: 'شاي', salePrice: 10 }, { id: '2', name: 'بيبسي', salePrice: 20 }]
  const fresh = [{ id: '1', salePrice: 10 }, { id: '2', salePrice: 20 }]
  assert.deepEqual(findPriceDrift(cart, fresh), { missing: [], changed: [] })
})

test('a changed price is reported by product name, separately from missing', () => {
  const cart = [{ id: '1', name: 'شاي', salePrice: 10 }, { id: '2', name: 'بيبسي', salePrice: 20 }]
  const fresh = [{ id: '1', salePrice: 10 }, { id: '2', salePrice: 25 }]
  assert.deepEqual(findPriceDrift(cart, fresh), { missing: [], changed: ['بيبسي'] })
})

test('a product missing from the fresh list is reported as missing, not as a price change', () => {
  const cart = [{ id: '1', name: 'شاي', salePrice: 10 }, { id: '2', name: 'بيبسي', salePrice: 20 }]
  const fresh = [{ id: '2', salePrice: 20 }]
  assert.deepEqual(findPriceDrift(cart, fresh), { missing: ['شاي'], changed: [] })
})
