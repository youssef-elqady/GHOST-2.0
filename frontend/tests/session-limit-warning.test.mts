import assert from 'node:assert/strict'
import test from 'node:test'
import { dismissWarning, dueWarnings, type TimedSessionLike } from '../lib/session-warning.ts'

// Item 8 (owner, 21 Dec 2026): the warning that a timed session is nearly over follows the player's play time, because
// a pause now extends the limit. It used to follow the wall clock, so it appeared (and told staff the session would
// close) while a paused session still had all its time left.
const now = Date.parse('2026-12-20T12:00:00Z')
const timed = (session: Record<string, unknown>) => session as unknown as TimedSessionLike

test('the warning counts the play time left, not the wall clock', () => {
  // A session that started a minute ago but has already played 41 of its 45 minutes: four minutes left.
  const sessions = [timed({
    id: 's1',
    startedAt: new Date(now - 60_000).toISOString(),
    status: 'Active',
    timeLimitMinutes: 45,
    billableSeconds: 41 * 60,
  })]

  const warnings = dueWarnings(sessions, now, {})

  assert.equal(warnings.length, 1)
  assert.equal(warnings[0].sessionId, 's1')
  assert.equal(warnings[0].remainingSeconds, 240)
})

test('a paused session past its wall-clock limit gets no warning, because it still has play time left', () => {
  // Two hours of wall clock, 20 minutes played: 25 minutes of play still owed, so nothing is about to end.
  const sessions = [timed({
    id: 's1',
    startedAt: new Date(now - 2 * 60 * 60_000).toISOString(),
    status: 'Active',
    timeLimitMinutes: 45,
    billableSeconds: 20 * 60,
  })]

  assert.deepEqual(dueWarnings(sessions, now, {}), [])
})

test('answering the warning clears it for that limit, and more time brings a fresh one', () => {
  const at41 = [timed({ id: 's1', startedAt: new Date(now).toISOString(), status: 'Active', timeLimitMinutes: 45, billableSeconds: 41 * 60 })]
  const first = dueWarnings(at41, now, {})
  assert.equal(first.length, 1)

  const answered = dismissWarning({}, 's1', first[0].limitKey)
  assert.deepEqual(dueWarnings(at41, now, answered), [])

  // The player stays: the limit is now 75 minutes, so 71 minutes of play leaves four minutes again.
  const extended = [timed({ id: 's1', startedAt: new Date(now).toISOString(), status: 'Active', timeLimitMinutes: 75, billableSeconds: 71 * 60 })]
  const again = dueWarnings(extended, now, answered)
  assert.equal(again.length, 1)
  assert.equal(again[0].remainingSeconds, 240)
})
