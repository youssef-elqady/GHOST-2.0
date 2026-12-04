import { test } from 'node:test'
import assert from 'node:assert/strict'
import { cartFingerprint, checkoutKeyFor, clearCheckoutKey, loadCheckoutKey, saveCheckoutKey, CHECKOUT_KEY_STORAGE } from '../lib/checkout-key.ts'

// Reviewer #2, 4 Dec 2026: a reload after a lost response must not bill twice. The key survives in sessionStorage bound to
// what is being sold, so the retry carries the key the server already saw.

function memoryStorage() {
  const map = new Map<string, string>()
  return { map, getItem: (k: string) => map.get(k) ?? null, setItem: (k: string, v: string) => { map.set(k, v) }, removeItem: (k: string) => { map.delete(k) } }
}

const sale = { items: [{ productId: 'p1', quantity: 2 }, { productId: 'p2', quantity: 1 }] }

test('a reload with the same cart reuses the key', () => {
  const storage = memoryStorage()
  const first = checkoutKeyFor(storage, cartFingerprint(sale), () => 'key-1')
  // the page reloaded: new mount, same storage, same cart
  const second = checkoutKeyFor(storage, cartFingerprint({ items: [{ productId: 'p2', quantity: 1 }, { productId: 'p1', quantity: 2 }] }), () => 'key-2')
  assert.equal(first, 'key-1')
  assert.equal(second, 'key-1')
})

test('a changed cart gets a new key', () => {
  const storage = memoryStorage()
  checkoutKeyFor(storage, cartFingerprint(sale), () => 'key-1')
  const changed = checkoutKeyFor(storage, cartFingerprint({ items: [{ productId: 'p1', quantity: 3 }, { productId: 'p2', quantity: 1 }] }), () => 'key-2')
  assert.equal(changed, 'key-2')
})

test('quantity, session, customer, price mode and discount are all part of the sale', () => {
  const base = cartFingerprint(sale)
  assert.notEqual(base, cartFingerprint({ ...sale, sessionId: 's1' }))
  assert.notEqual(base, cartFingerprint({ ...sale, customerId: 'c1' }))
  assert.notEqual(base, cartFingerprint({ ...sale, special: true }))
  assert.notEqual(base, cartFingerprint({ ...sale, discount: { type: 'Percent', value: 10, reason: 'خصم' } }))
  assert.equal(base, cartFingerprint({ ...sale, discount: null }))
})

test('a finished sale clears the key', () => {
  const storage = memoryStorage()
  checkoutKeyFor(storage, cartFingerprint(sale), () => 'key-1')
  clearCheckoutKey(storage)
  assert.equal(loadCheckoutKey(storage, cartFingerprint(sale)), null)
  assert.equal(storage.map.has(CHECKOUT_KEY_STORAGE), false)
  assert.equal(checkoutKeyFor(storage, cartFingerprint(sale), () => 'key-2'), 'key-2')
})

test('broken storage never loses the sale: a key is still made and used', () => {
  const broken = { getItem: () => { throw new Error('blocked') }, setItem: () => { throw new Error('blocked') }, removeItem: () => { throw new Error('blocked') } }
  assert.equal(checkoutKeyFor(broken, 'fp', () => 'key-1'), 'key-1')
  assert.equal(loadCheckoutKey(broken, 'fp'), null)
  saveCheckoutKey(broken, 'fp', 'key-1') // must not throw
  clearCheckoutKey(broken) // must not throw
})
