import test from 'node:test'
import assert from 'node:assert/strict'
import { parseMoney } from '../lib/money.ts'

test('parseMoney reads Arabic digits and separators and rejects junk', () => {
  assert.equal(parseMoney('١٢٫٥'), 12.5)
  assert.equal(parseMoney('12,5'), 12.5)
  assert.equal(parseMoney(' ٤٠ '), 40)
  assert.equal(parseMoney('1٬200'), 1200)
  assert.ok(Number.isNaN(parseMoney('')))
  assert.ok(Number.isNaN(parseMoney('12abc')))
  assert.ok(Number.isNaN(parseMoney('-5')))
})
