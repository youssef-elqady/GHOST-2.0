import test from 'node:test'
import assert from 'node:assert/strict'
import { ledgerKindLabel, ledgerRange, ledgerReference, signedQuantity } from '../lib/ingredient-ledger.ts'

test('ledger kinds read as delivery, sale deduction, staff use and adjustment', () => {
  assert.equal(ledgerKindLabel('Delivery'), 'توريد')
  assert.equal(ledgerKindLabel('SaleDeduction'), 'خصم من بيع')
  assert.equal(ledgerKindLabel('StaffUse'), 'استهلاك موظف')
  assert.equal(ledgerKindLabel('Adjustment'), 'تسوية')
})

test('ledger reference names the invoice, the sale number, or the reason', () => {
  assert.equal(ledgerReference('Sale', '2026-0007'), 'فاتورة بيع 2026-0007')
  assert.equal(ledgerReference('Invoice', 'INV-9'), 'فاتورة توريد INV-9')
  assert.equal(ledgerReference('Reason', 'جرد آخر الشهر'), 'جرد آخر الشهر')
  assert.equal(ledgerReference('Reason', 'Receipt rejected: غلط'), 'رفض إيصال: غلط')
})

test('ledger quantity carries its direction', () => {
  const f = (n: number) => String(n)
  assert.equal(signedQuantity(5000, f), '+5000')
  assert.equal(signedQuantity(-250, f), '-250')
})

test('ledger date range runs from the start of the first day to the start of the day after the last', () => {
  const r = ledgerRange('2026-12-01', '2026-12-03', 'Africa/Cairo')
  assert.equal(r.invalid, false)
  assert.equal(r.from, '2026-11-30T22:00:00.000Z')
  assert.equal(r.to, '2026-12-03T22:00:00.000Z')
  assert.deepEqual(ledgerRange('', '', 'Africa/Cairo'), { invalid: false, from: undefined, to: undefined })
  assert.equal(ledgerRange('2026-12-05', '2026-12-01', 'Africa/Cairo').invalid, true)
})
