import { test } from 'node:test'
import assert from 'node:assert/strict'
import { withAttemptKey, isDefiniteRejection } from '../lib/attempt-key.ts'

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
