import { test } from 'node:test'
import assert from 'node:assert/strict'

// TEMPORARY, 21 Dec 2026: proves the frontend test job now fails the build when a test fails. Removed in the next
// commit, immediately after the red run is recorded.
test('a deliberately failing test, to prove the gate is real', () => {
  assert.equal(1, 2, 'this failure is intentional and temporary')
})
