import { test } from 'node:test'
import assert from 'node:assert/strict'
import { confirmBlockedReason, type ConfirmGateInput } from '../lib/confirm-gate.ts'

// Reviewer #2, 4 Dec 2026: with the quote failed the screen showed a products-only total, and the cashier took the wrong
// cash. Confirm is unavailable until the server's total for this sale is in hand.

const ready: ConfirmGateInput = { hasShift: true, hasLines: true, discountValid: true, shortPay: false, allowDebt: false, quoteReady: true, quoteFailed: false }

test('a complete sale with the server total may be confirmed', () => {
  assert.equal(confirmBlockedReason(ready), null)
})

test('a failed quote blocks the sale and asks for a retry', () => {
  const reason = confirmBlockedReason({ ...ready, quoteReady: false, quoteFailed: true })
  assert.ok(reason)
  assert.match(reason!, /تعذر حساب الإجمالي/)
  assert.match(reason!, /إعادة المحاولة/)
})

test('a quote still loading blocks the sale', () => {
  const reason = confirmBlockedReason({ ...ready, quoteReady: false, quoteFailed: false })
  assert.ok(reason)
  assert.match(reason!, /انتظر/)
})

test('the older refusals keep their own words', () => {
  assert.match(confirmBlockedReason({ ...ready, hasShift: false })!, /شيفت/)
  assert.match(confirmBlockedReason({ ...ready, hasLines: false })!, /السلة/)
  assert.match(confirmBlockedReason({ ...ready, discountValid: false })!, /الخصم/)
  assert.match(confirmBlockedReason({ ...ready, shortPay: true })!, /دين/)
  assert.equal(confirmBlockedReason({ ...ready, shortPay: true, allowDebt: true }), null)
})
