import { test } from 'node:test'
import assert from 'node:assert/strict'
import { recordConsumption } from '../lib/api-expenses.ts'

// Reviewer #2, 4 Dec 2026: a staff take was sent with a fresh key on every call, so a double tap charged the person twice
// and took the stock twice. The key is now stable for the same take.

const bodies: Record<string, unknown>[] = []
const realFetch = globalThis.fetch

function stubFetch() {
  bodies.length = 0
  globalThis.fetch = ((_url: string, init?: RequestInit) => {
    bodies.push(JSON.parse(String(init?.body ?? '{}')))
    return Promise.resolve(new Response(JSON.stringify({ id: 'c1', amount: 30, unitPrice: 15, stockAfter: 8 }), { status: 200, headers: { 'content-type': 'application/json' } }))
  }) as typeof fetch
}

test('a double tap sends one key, so the server records one row and takes the stock once', async () => {
  stubFetch()
  try {
    // Two taps while the first is still in flight: the second must carry the first one's key.
    await Promise.all([recordConsumption('token', { productId: 'p1', quantity: 2 }), recordConsumption('token', { productId: 'p1', quantity: 2 })])
    assert.equal(bodies.length, 2)
    assert.equal(bodies[0].idempotencyKey, bodies[1].idempotencyKey)
    assert.equal(bodies[0].productId, 'p1')
    assert.equal(bodies[0].quantity, 2)
  } finally { globalThis.fetch = realFetch }
})

test('a take entered again after it went through is a new take, and a different quantity is always new', async () => {
  stubFetch()
  try {
    await recordConsumption('token', { productId: 'p1', quantity: 2 })
    await recordConsumption('token', { productId: 'p1', quantity: 2 })
    await recordConsumption('token', { productId: 'p1', quantity: 3 })
    assert.notEqual(bodies[0].idempotencyKey, bodies[1].idempotencyKey)
    assert.notEqual(bodies[0].idempotencyKey, bodies[2].idempotencyKey)
  } finally { globalThis.fetch = realFetch }
})

test('a key supplied by the caller is used as it is', async () => {
  stubFetch()
  try {
    await recordConsumption('token', { productId: 'p2', quantity: 1, staffUserId: 'u1', idempotencyKey: 'fixed-key' })
    assert.equal(bodies[0].idempotencyKey, 'fixed-key')
    assert.equal(bodies[0].staffUserId, 'u1')
  } finally { globalThis.fetch = realFetch }
})
