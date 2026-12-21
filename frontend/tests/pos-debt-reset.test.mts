import assert from 'node:assert/strict'
import test from 'node:test'
import { debtAmountKey } from '../lib/pos-debt.ts'

// Suppression 4 of 7, components/staff-pos.tsx:224 (21 Dec 2026). The "دين" tick is an explicit choice that belongs to the
// amounts on screen: changing the received amount or the total clears it, so a sale is never booked on credit by a tick
// left over from other numbers. The effect watches this key, so the key must change exactly when one of them changes.

test('the tick survives anything that is not a change of the amounts', () => {
  assert.equal(debtAmountKey('100', 250), debtAmountKey('100', 250))
})

test('changing the amount received clears the tick', () => {
  assert.notEqual(debtAmountKey('100', 250), debtAmountKey('150', 250))
  assert.notEqual(debtAmountKey('100', 250), debtAmountKey('', 250))
})

test('changing the total clears the tick, even when the amount received did not move', () => {
  assert.notEqual(debtAmountKey('100', 250), debtAmountKey('100', 300))
})

test('received is the text in the field, so retyping it clears the tick even when it parses the same', () => {
  // 100 and 100. are the same amount to the parser, and different amounts to this rule: the tick was given for what was
  // on screen, and the screen changed. This is the behaviour today, pinned rather than corrected.
  assert.notEqual(debtAmountKey('100', 250), debtAmountKey('100.', 250))
  assert.notEqual(debtAmountKey('100', 250), debtAmountKey('100 ', 250))
})
