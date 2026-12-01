import test from 'node:test'
import assert from 'node:assert/strict'
import { invoiceFlag } from '../lib/invoice-flags.ts'

test('special price gets its own flag, below debt and above discount', () => {
  assert.equal(invoiceFlag({ status: 'Paid', isSpecialPrice: true }), 'special')
  assert.equal(invoiceFlag({ status: 'Paid', isSpecialPrice: true, discountAmount: 5 }), 'special')
  assert.equal(invoiceFlag({ status: 'Paid', isSpecialPrice: true, debtAmount: 10 }), 'debt')
  assert.equal(invoiceFlag({ status: 'Refunded', isSpecialPrice: true }), null)
})
