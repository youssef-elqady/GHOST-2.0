import assert from 'node:assert/strict'
import test from 'node:test'
import { chargeableProducts, nextLineToSettle, personMatches, settleAmountFor, settleSpillsOver, takeAmountValid, takeItemLine } from '../lib/person-takes.ts'

const line = (debtId: string, takenAt: string, amount: number, paid: number) =>
  ({ debtId, takenAt, amount, paid, remaining: amount - paid, reason: 'سحب كاش', status: 'Open', shiftId: null, items: [] })

// Owner, 11 Dec 2026: his children are not staff. What they take sits on their name as a debt and he settles it, so
// the screen must settle the oldest thing they took first and never pay more than that line still owes.
test('the oldest line that still owes is the one settled', () => {
  const lines = [line('b', '2026-12-10T18:00:00Z', 100, 0), line('a', '2026-12-09T18:00:00Z', 50, 0)]
  assert.equal(nextLineToSettle(lines)?.debtId, 'a')
})

test('a line that is already paid is skipped', () => {
  const lines = [line('a', '2026-12-09T18:00:00Z', 50, 50), line('b', '2026-12-10T18:00:00Z', 100, 0)]
  assert.equal(nextLineToSettle(lines)?.debtId, 'b')
})

test('nothing left to settle returns null instead of a line', () => {
  assert.equal(nextLineToSettle([line('a', '2026-12-09T18:00:00Z', 50, 50)]), null)
  assert.equal(nextLineToSettle([]), null)
})

test('the money against one line never goes past what that line still owes', () => {
  const l = line('a', '2026-12-09T18:00:00Z', 200, 50)
  assert.equal(settleAmountFor(l, 400), 150)
  assert.equal(settleAmountFor(l, 20), 20)
  assert.equal(settleAmountFor(l, 0), 0)
  assert.equal(settleAmountFor(l, -5), 0)
  assert.equal(settleAmountFor(l, Number.NaN), 0)
})

test('asking for more than the line owes is flagged so the rest stays visible on the name', () => {
  const l = line('a', '2026-12-09T18:00:00Z', 200, 50)
  assert.equal(settleSpillsOver(l, 400), true)
  assert.equal(settleSpillsOver(l, 150), false)
})

test('typing a name filters the people already on the ledger, and a picked person shows no list', () => {
  const people = [{ id: '1', name: 'رضا أحمد' }, { id: '2', name: 'سيد' }]
  assert.deepEqual(personMatches(people, 'رضا', null).map((p) => p.id), ['1'])
  assert.deepEqual(personMatches(people, '  رضا  ', null).map((p) => p.id), ['1'])
  assert.deepEqual(personMatches(people, 'رضا', { id: '1' }), [])
  assert.deepEqual(personMatches(people, '', null), [])
})

test('only a product with a shelf price can be charged to a name', () => {
  const products = [{ salePrice: 25 }, { salePrice: 0 }, { salePrice: -1 }, { salePrice: Number.NaN }]
  assert.deepEqual(chargeableProducts(products), [{ salePrice: 25 }])
})

test('a cash take has to be a positive amount', () => {
  assert.equal(takeAmountValid(10), true)
  assert.equal(takeAmountValid(0), false)
  assert.equal(takeAmountValid(-10), false)
  assert.equal(takeAmountValid(Number.NaN), false)
})

// Main, 11 Dec 2026: the goods cell read scrambled because the server's "name × 2 = 30.00" reorders under bidi. The
// screen now reads the parts and places each one, so the admin gets name, then quantity, then price, each once.
test('a goods line is read as its name, its quantity and its price', () => {
  assert.deepEqual(takeItemLine('شيبسي × 2 = 30.00'), { name: 'شيبسي', quantity: '2', amount: 30 })
  assert.deepEqual(takeItemLine('عصير × 1 = 10.50'), { name: 'عصير', quantity: '1', amount: 10.5 })
})

test('a product name with a space keeps all of it', () => {
  assert.deepEqual(takeItemLine('شيبسي بالجبنة × 3 = 45.00'), { name: 'شيبسي بالجبنة', quantity: '3', amount: 45 })
})

test('a line that is not in that shape is shown as it came, not thrown away', () => {
  assert.deepEqual(takeItemLine('صنف محذوف × 1 = 5.00'), { name: 'صنف محذوف', quantity: '1', amount: 5 })
  assert.deepEqual(takeItemLine('ملاحظة حرة'), { name: 'ملاحظة حرة', quantity: '', amount: null })
})
