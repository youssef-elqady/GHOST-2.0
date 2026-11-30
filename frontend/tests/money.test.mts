import test from 'node:test'
import assert from 'node:assert/strict'
import { parseMoney, formatMoney } from '../lib/money.ts'

test('parseMoney reads Arabic digits and separators and rejects junk', () => {
  assert.equal(parseMoney('١٢٫٥'), 12.5)
  assert.equal(parseMoney('12,5'), 12.5)
  assert.equal(parseMoney(' ٤٠ '), 40)
  assert.equal(parseMoney('1٬200'), 1200)
  assert.ok(Number.isNaN(parseMoney('')))
  assert.ok(Number.isNaN(parseMoney('12abc')))
  assert.ok(Number.isNaN(parseMoney('-5')))
})

test('formatMoney uses Western digits, grouping and the ج.م suffix', () => {
  const out = formatMoney(1234.5)
  assert.match(out, /^[0-9\u066C\u066B.,\u00A0 ]+ ج\.م$/)
  assert.ok(!/[٠-٩]/.test(out))
  assert.ok(out.endsWith(' ج.م'))
})
