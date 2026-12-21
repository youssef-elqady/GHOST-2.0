import assert from 'node:assert/strict'
import test from 'node:test'
import { liveQuoteScope } from '../lib/live-quote.ts'

// Suppression 5 of 7, components/staff-pos.tsx:261 (21 Dec 2026). While products are added to a running session the screen
// shows what that session costs right now, from the server's own quote, and it asks again every 30 seconds. With no
// running session, or with no open shift, there is nothing to quote: no request is made, the previous session's quote is
// cleared, and its error banner goes with it.

test('with no running session there is nothing to quote', () => {
  assert.deepEqual(liveQuoteScope(null, 'shift-1'), { load: false })
})

test('with no open shift there is nothing to quote either', () => {
  assert.deepEqual(liveQuoteScope('run-1', null), { load: false })
  assert.deepEqual(liveQuoteScope(null, null), { load: false })
})

test('a running session on an open shift is quoted for that session, not for anything else', () => {
  assert.deepEqual(liveQuoteScope('run-1', 'shift-1'), { load: true, sessionId: 'run-1', shiftId: 'shift-1' })
})

test('the quote follows the session the cashier moved to, so the previous total cannot linger', () => {
  const first = liveQuoteScope('run-1', 'shift-1')
  const second = liveQuoteScope('run-2', 'shift-1')
  assert.equal(first.load && second.load && first.sessionId !== second.sessionId, true)
  assert.deepEqual(liveQuoteScope('run-2', null), { load: false })
})
