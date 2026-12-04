import { test } from 'node:test'
import assert from 'node:assert/strict'
import { configureRequestTimeouts, isDeadlineError, isWrite, timeoutError, timeoutFor, UnknownResultError, READ_TIMEOUT_MESSAGE, WRITE_UNKNOWN_MESSAGE, READ_TIMEOUT_MS, WRITE_TIMEOUT_MS } from '../lib/request-timeout.ts'
import { request } from '../lib/ghost-api.ts'

// Reviewer #2, 4 Dec 2026: a call that never answers must not hang the screen. A read says nothing changed and can be
// retried; a write says the result is unknown and must not be sent again before the invoice log is checked.

test('reads and writes are told apart', () => {
  assert.equal(isWrite(undefined), false)
  assert.equal(isWrite({ method: 'GET' }), false)
  assert.equal(isWrite({ method: 'head' }), false)
  assert.equal(isWrite({ method: 'POST' }), true)
  assert.equal(isWrite({ method: 'PUT' }), true)
  assert.equal(isWrite({ method: 'DELETE' }), true)
})

test('a timed-out write ends in "result unknown", never in a blind retry', () => {
  const error = timeoutError({ method: 'POST' })
  assert.ok(error instanceof UnknownResultError)
  assert.equal(error.message, WRITE_UNKNOWN_MESSAGE)
  assert.match(error.message, /سجل الفواتير/)
  assert.match(error.message, /لا تُعد الإرسال/)
})

test('a timed-out read says nothing changed and can be retried', () => {
  const error = timeoutError({ method: 'GET' })
  assert.ok(!(error instanceof UnknownResultError))
  assert.equal(error.message, READ_TIMEOUT_MESSAGE)
  assert.match(error.message, /لم يتغيّر شيء/)
})

test('the deadline differs by kind, and tests can shorten it', () => {
  assert.equal(timeoutFor({ method: 'GET' }), READ_TIMEOUT_MS)
  assert.equal(timeoutFor({ method: 'POST' }), WRITE_TIMEOUT_MS)
  configureRequestTimeouts({ readMs: 40, writeMs: 60 })
  assert.equal(timeoutFor({ method: 'GET' }), 40)
  assert.equal(timeoutFor({ method: 'POST' }), 60)
})

test('a deadline shows up as a deadline, not as a connection failure', () => {
  assert.equal(isDeadlineError(Object.assign(new Error('aborted'), { name: 'AbortError' })), true)
  assert.equal(isDeadlineError(Object.assign(new Error('timeout'), { name: 'TimeoutError' })), true)
  assert.equal(isDeadlineError(new Error('ECONNREFUSED')), false)
})

test('request() turns a never-answering write into UnknownResultError, and a never-answering read into a retry message', async () => {
  const realFetch = globalThis.fetch
  // AbortSignal.timeout uses an unref'd timer in Node, so keep the event loop alive while the deadline fires.
  const keepAlive = setInterval(() => {}, 10)
  // A server that accepts the connection and never answers: the call only ends because of the deadline.
  globalThis.fetch = ((_url: string, init?: RequestInit) => new Promise((_resolve, reject) => {
    init?.signal?.addEventListener('abort', () => reject(Object.assign(new Error('aborted'), { name: 'AbortError' })))
  })) as typeof fetch
  try {
    configureRequestTimeouts({ readMs: 30, writeMs: 30 })
    await assert.rejects(() => request('/api/sales', { method: 'POST', body: '{}' }, 'token'), (e: unknown) => e instanceof UnknownResultError)
    await assert.rejects(() => request('/api/products', undefined, 'token'), (e: unknown) => e instanceof Error && e.message === READ_TIMEOUT_MESSAGE && !(e instanceof UnknownResultError))
  } finally {
    clearInterval(keepAlive)
    globalThis.fetch = realFetch
    configureRequestTimeouts({ readMs: READ_TIMEOUT_MS, writeMs: WRITE_TIMEOUT_MS })
  }
})

test('a compute-only POST times out like a read: retry, never "result unknown"', async () => {
  const realFetch = globalThis.fetch
  const keepAlive = setInterval(() => {}, 10)
  globalThis.fetch = ((_url: string, init?: RequestInit) => new Promise((_resolve, reject) => {
    init?.signal?.addEventListener('abort', () => reject(Object.assign(new Error('aborted'), { name: 'AbortError' })))
  })) as typeof fetch
  try {
    configureRequestTimeouts({ readMs: 30, writeMs: 30 })
    // the quote endpoint writes nothing, so it is requested as read-only even though it is a POST
    await assert.rejects(() => request('/api/sales/quote', { method: 'POST', body: '{}' }, 'token', undefined, true),
      (e: unknown) => e instanceof Error && e.message === READ_TIMEOUT_MESSAGE && !(e instanceof UnknownResultError))
    // and the same POST without that flag still ends as unknown, so the flag is what changes it
    await assert.rejects(() => request('/api/sales/checkout', { method: 'POST', body: '{}' }, 'token'), (e: unknown) => e instanceof UnknownResultError)
  } finally {
    clearInterval(keepAlive)
    globalThis.fetch = realFetch
    configureRequestTimeouts({ readMs: READ_TIMEOUT_MS, writeMs: WRITE_TIMEOUT_MS })
  }
})
