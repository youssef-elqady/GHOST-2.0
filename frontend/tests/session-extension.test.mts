import { test } from 'node:test'
import assert from 'node:assert/strict'
import { validExtraMinutes } from '../lib/session-extension.ts'

// Reviewer #2, 4 Dec 2026: extra minutes are billed, so only 5..720 whole minutes may be sent.

test('a whole number in range is sent as it was typed', () => {
  assert.equal(validExtraMinutes('5'), 5)
  assert.equal(validExtraMinutes('30'), 30)
  assert.equal(validExtraMinutes('720'), 720)
})

test('Arabic digits count as the same number', () => {
  assert.equal(validExtraMinutes('٣٠'), 30)
})

test('out of range, zero, empty, decimals and junk are refused', () => {
  for (const raw of ['', ' ', '0', '4', '721', '99999', '7.5', '-10', 'abc', '٣٦٠٠']) {
    assert.equal(validExtraMinutes(raw), null, raw)
  }
})
