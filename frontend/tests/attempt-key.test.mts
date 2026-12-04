import { test } from 'node:test'
import assert from 'node:assert/strict'
import { withAttemptKey, isDefiniteRejection, ATTEMPT_KEY_TTL_MS } from '../lib/attempt-key.ts'

// Reviewer #2, 4 Dec 2026: the key must survive an ambiguous failure (a retry cannot double the entry) and must be dropped
// after a definite rejection (the same entry, entered again later, is legitimate and must not be swallowed).

const rejection = (status: number) => Object.assign(new Error('refused'), { status })

test('a definite rejection drops the key', async () => {
  const keys: string[] = []
  await assert.rejects(() => withAttemptKey('expense', { amount: 100 }, (key) => { keys.push(key); return Promise.reject(rejection(400)) }))
  await assert.rejects(() => withAttemptKey('expense', { amount: 100 }, (key) => { keys.push(key); return Promise.reject(rejection(409)) }))
  assert.notEqual(keys[0], keys[1])
})

test('an ambiguous failure keeps the key, so a retry cannot double the entry', async () => {
  const keys: string[] = []
  await assert.rejects(() => withAttemptKey('expense', { amount: 100 }, (key) => { keys.push(key); return Promise.reject(new Error('network down')) }))
  await assert.rejects(() => withAttemptKey('expense', { amount: 100 }, (key) => { keys.push(key); return Promise.reject(rejection(503)) }))
  assert.equal(keys[0], keys[1])
})

test('a success drops the key', async () => {
  const keys: string[] = []
  await withAttemptKey('expense', { amount: 100 }, (key) => { keys.push(key); return Promise.resolve('ok') })
  await withAttemptKey('expense', { amount: 100 }, (key) => { keys.push(key); return Promise.resolve('ok') })
  assert.notEqual(keys[0], keys[1])
})

test('only 4xx counts as a definite rejection', () => {
  assert.equal(isDefiniteRejection(rejection(400)), true)
  assert.equal(isDefiniteRejection(rejection(499)), true)
  assert.equal(isDefiniteRejection(rejection(500)), false)
  assert.equal(isDefiniteRejection(new Error('timeout')), false)
  assert.equal(isDefiniteRejection(null), false)
})

test('an unfinished attempt is forgotten after the TTL, so a later identical entry is not swallowed', async (t) => {
  const keys: string[] = []
  let clock = Date.now()
  t.mock.method(Date, 'now', () => clock)
  await assert.rejects(() => withAttemptKey('expense', { amount: 250 }, (key) => { keys.push(key); return Promise.reject(new Error('network down')) }))
  clock += ATTEMPT_KEY_TTL_MS - 1000
  await assert.rejects(() => withAttemptKey('expense', { amount: 250 }, (key) => { keys.push(key); return Promise.reject(new Error('network down')) }))
  assert.equal(keys[0], keys[1]) // within the window of the send: the same attempt, retried
  // Nothing touched it for the whole window: the attempt is abandoned, and the same content entered now is a new entry.
  clock += ATTEMPT_KEY_TTL_MS + 1000
  await assert.rejects(() => withAttemptKey('expense', { amount: 250 }, (key) => { keys.push(key); return Promise.reject(new Error('network down')) }))
  assert.notEqual(keys[1], keys[2])
})

// Reviewer #2, 4 Dec 2026 (P3): the key lived in an in-memory Map, so a reload lost it and a retry after a lost response
// recorded the expense or payment twice. It lives in sessionStorage now, and its clock runs from the send.
function memoryStorage() {
  const map = new Map<string, string>()
  return { map, getItem: (k: string) => map.get(k) ?? null, setItem: (k: string, v: string) => { map.set(k, v) }, removeItem: (k: string) => { map.delete(k) } }
}

test('a reload after an ambiguous failure reuses the key, so the entry is recorded once', async () => {
  const storage = memoryStorage()
  const keys: string[] = []
  let clock = 1_000_000
  const now = () => clock
  await assert.rejects(() => withAttemptKey('expense', { amount: 250 }, (key) => { keys.push(key); return Promise.reject(new Error('network down')) }, storage, now))
  // The screen reloads: new memory, same sessionStorage.
  clock += 30_000
  await assert.rejects(() => withAttemptKey('expense', { amount: 250 }, (key) => { keys.push(key); return Promise.reject(new Error('network down')) }, storage, now))
  assert.equal(keys[0], keys[1])
})

test('the key clock runs from the send, not from the first attempt', async () => {
  const storage = memoryStorage()
  const keys: string[] = []
  let clock = 1_000_000
  const now = () => clock
  await assert.rejects(() => withAttemptKey('supplier-payment', { amount: 900 }, (key) => { keys.push(key); return Promise.reject(new Error('timeout')) }, storage, now))
  // A reload a minute after the send still carries the same key, so the payment cannot be recorded twice.
  clock += 60_000
  await assert.rejects(() => withAttemptKey('supplier-payment', { amount: 900 }, (key) => { keys.push(key); return Promise.reject(new Error('timeout')) }, storage, now))
  assert.equal(keys[1], keys[0])
  // An entry nobody retried for six minutes is abandoned: the same content entered now is a separate payment.
  clock += 6 * 60_000
  await assert.rejects(() => withAttemptKey('supplier-payment', { amount: 900 }, (key) => { keys.push(key); return Promise.reject(new Error('timeout')) }, storage, now))
  assert.notEqual(keys[2], keys[0])
})

test('a success clears the stored key, and a later identical entry gets a new one', async () => {
  const storage = memoryStorage()
  const keys: string[] = []
  let clock = 1_000_000
  const now = () => clock
  await withAttemptKey('expense', { amount: 40 }, (key) => { keys.push(key); return Promise.resolve('ok') }, storage, now)
  clock += 1000
  await withAttemptKey('expense', { amount: 40 }, (key) => { keys.push(key); return Promise.resolve('ok') }, storage, now)
  assert.notEqual(keys[0], keys[1])
})
