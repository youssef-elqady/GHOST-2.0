import { test } from 'node:test'
import assert from 'node:assert/strict'
import { cartLineView, findPriceDrift } from '../lib/price-check.ts'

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

test('a cart line shows the price the server will charge, not the shelf price, when they differ', () => {
  // Shelf 100, special 80, one unit: the quote charges 80.
  const view = cartLineView({ quantity: 1, salePrice: 100 }, { unitPrice: 80 })
  assert.deepEqual(view, { unitPrice: 80, lineTotal: 80, specialPrice: true })
})

test('three units at the special price add up to the total printed beside the cart', () => {
  const view = cartLineView({ quantity: 3, salePrice: 100 }, { unitPrice: 80 })
  assert.equal(view.unitPrice, 80)
  assert.equal(view.lineTotal, 240)
})

test('the line total follows the quantity on screen, not a quote that has not caught up with the last tap', () => {
  // The cashier tapped +1 twice; the quote still holds the one-unit price for this line.
  const view = cartLineView({ quantity: 3, salePrice: 100 }, { unitPrice: 80 })
  assert.equal(view.lineTotal, 240)
})

test('a normal-price line is not marked as special', () => {
  const view = cartLineView({ quantity: 2, salePrice: 50 }, { unitPrice: 50 })
  assert.deepEqual(view, { unitPrice: 50, lineTotal: 100, specialPrice: false })
})

test('before the quote arrives the line falls back to the shelf price, the same fallback the total uses', () => {
  const view = cartLineView({ quantity: 2, salePrice: 50 }, undefined)
  assert.deepEqual(view, { unitPrice: 50, lineTotal: 100, specialPrice: false })
})
