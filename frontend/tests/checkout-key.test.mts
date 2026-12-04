import { test } from 'node:test'
import assert from 'node:assert/strict'
import { cartFingerprint, checkoutKeyFor, clearCheckoutKey, loadCheckoutKey, saveCheckoutKey, touchCheckoutKey, CHECKOUT_KEY_STORAGE, CHECKOUT_KEY_TTL_MS } from '../lib/checkout-key.ts'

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

test('a key older than the TTL is not reused: the same cart later is a new sale', () => {
  const storage = memoryStorage()
  const fingerprint = cartFingerprint(sale)
  saveCheckoutKey(storage, fingerprint, 'old-key')
  const stored = JSON.parse(storage.getItem(CHECKOUT_KEY_STORAGE)!) as { at: number }
  assert.equal(loadCheckoutKey(storage, fingerprint, stored.at + 1000), 'old-key') // within the window: still the same attempt
  assert.equal(loadCheckoutKey(storage, fingerprint, stored.at + CHECKOUT_KEY_TTL_MS + 1), null) // abandoned: a new sale
  assert.equal(checkoutKeyFor(storage, fingerprint, () => 'new-key', stored.at + CHECKOUT_KEY_TTL_MS + 1), 'new-key')
})

// Reviewer #2, 4 Dec 2026 (P3): the five minutes ran from when the cart was built. A cart that took six minutes to pay,
// then a lost response and a reload, produced a NEW key and the sale was recorded twice.
test('a reload after the send reuses the key the server already saw, even six minutes after the cart was built', () => {
  const storage = memoryStorage()
  const built = 1_000_000
  const first = checkoutKeyFor(storage, 'sale-a', () => 'key-1', built)
  assert.equal(first, 'key-1')

  // The cashier takes six minutes to pay; the key is re-stamped at the moment of the send.
  const sentAt = built + 6 * 60_000
  touchCheckoutKey(storage, 'sale-a', sentAt)

  // The response is lost and the screen reloads a minute after the send: same key, so the server answers with the first invoice.
  assert.equal(checkoutKeyFor(storage, 'sale-a', () => 'key-2', sentAt + 60_000), 'key-1')
})

test('without a send, an old key is still dropped after five minutes', () => {
  const storage = memoryStorage()
  const built = 1_000_000
  assert.equal(checkoutKeyFor(storage, 'sale-a', () => 'key-1', built), 'key-1')
  assert.equal(checkoutKeyFor(storage, 'sale-a', () => 'key-2', built + 6 * 60_000), 'key-2')
})

test('a touch never resurrects a key for a different cart', () => {
  const storage = memoryStorage()
  const built = 1_000_000
  checkoutKeyFor(storage, 'sale-a', () => 'key-1', built)
  touchCheckoutKey(storage, 'sale-b', built + 1000)
  assert.equal(checkoutKeyFor(storage, 'sale-b', () => 'key-2', built + 2000), 'key-2')
})
