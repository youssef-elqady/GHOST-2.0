/**
 * The two ways a money figure could quietly become a different number: a cell with no digits read as zero, and the
 * Arabic decimal separator stripped so 123.45 became 12345. Both are checked here, and so is the recorder refusing a
 * value that is not whole piasters.
 */
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { moneyFromText, record } from '../staging/support/numbers.ts'

test('a western figure with separators reads as the number', () => {
  assert.equal(moneyFromText('1,200.00'), 1200)
  assert.equal(moneyFromText('ج.م 50.50'), 50.5)
})

test('Arabic-Indic digits read as the number', () => {
  assert.equal(moneyFromText('١٢٣'), 123)
  assert.equal(moneyFromText('٤٥'), 45)
})

test('the Arabic decimal separator is a decimal point, not decoration', () => {
  // ١٢٣٫٤٥ is 123.45. Stripping the separator used to make it 12345 - a hundredfold error in a money check.
  assert.equal(moneyFromText('١٢٣٫٤٥'), 123.45)
  assert.equal(moneyFromText('١٬٢٣٤٫٥٠'), 1234.5)
})

test('the minus the venue prints stays a minus', () => {
  assert.equal(moneyFromText('-20'), -20)
  assert.equal(moneyFromText('−20'), -20)
})

test('a cell with no digits is refused, not read as zero', () => {
  assert.throws(() => moneyFromText(''), /no digits is not zero/)
  assert.throws(() => moneyFromText('   '), /no digits is not zero/)
  assert.throws(() => moneyFromText('—'), /no digits is not zero/)
  assert.throws(() => moneyFromText('لا يوجد'), /no digits is not zero/)
  assert.throws(() => moneyFromText('ج.م'), /no digits is not zero/)
})

test('a value that is not a finite number cannot be recorded', () => {
  assert.throws(() => record('x', 'api', Number.NaN), /not a finite number/)
  assert.throws(() => record('x', 'api', Number.POSITIVE_INFINITY), /not a finite number/)
  assert.throws(() => record('x', 'api', undefined as unknown as number), /not a finite number/)
})

test('a value that is not whole piasters cannot be recorded', () => {
  assert.throws(() => record('x', 'api', 12.345), /not a whole number of piasters/)
})
