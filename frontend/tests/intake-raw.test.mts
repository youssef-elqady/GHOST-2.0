import { test } from 'node:test'
import assert from 'node:assert/strict'
import { rawPackageEntry, rawTotalWeightEntry, rawPieceEntry, receiptKind, receiptBelongsToTab } from '../lib/intake-raw.ts'

// The owner's four things on a raw material delivery: net weight, package price, package or piece count, and the money.

test('a milk delivery of 3 packs of 900 g at 240 each enters 2,700 g at the price of one gram', () => {
  const entry = rawPackageEntry(3, 900, 240)
  assert.equal(entry.quantity, 2700)
  assert.equal(entry.total, 720)
  assert.equal(entry.unitCost, 0.2667) // 240 / 900
})

test('the total paid is the packages times the package price, never the rounded unit cost times the weight', () => {
  // 7 packs of 250 g at 13.75: rounding the unit cost first would drift the money by a piaster.
  const entry = rawPackageEntry(7, 250, 13.75)
  assert.equal(entry.quantity, 1750)
  assert.equal(entry.total, 96.25)
  assert.equal(entry.unitCost, 0.055)
})

test('a sack weighed whole uses the total net weight and still pays for the packages', () => {
  const entry = rawTotalWeightEntry(2, 22.5, 150)
  assert.equal(entry.quantity, 22.5)
  assert.equal(entry.total, 300)
  assert.equal(entry.unitCost, 13.3333)
})

test('a piece-counted ingredient is pieces times the price of one piece', () => {
  const entry = rawPieceEntry(500, 0.9)
  assert.equal(entry.quantity, 500)
  assert.equal(entry.unitCost, 0.9)
  assert.equal(entry.total, 450)
})

test('an empty delivery yields zero instead of dividing by zero', () => {
  assert.deepEqual(rawPackageEntry(0, 900, 240), { quantity: 0, unitCost: 0, total: 0 })
  assert.deepEqual(rawTotalWeightEntry(1, 0, 240), { quantity: 0, unitCost: 0, total: 240 })
  assert.deepEqual(rawPieceEntry(0, 2), { quantity: 0, unitCost: 0, total: 0 })
})

test('a receipt is filed by what its lines are, and a mixed receipt shows on both tabs', () => {
  const ingredients = new Set(['milk', 'coffee'])
  const kind = (id: string) => ingredients.has(id)

  assert.equal(receiptKind(['milk'], kind), 'ingredients')
  assert.equal(receiptKind(['cola'], kind), 'ready')
  assert.equal(receiptKind(['milk', 'cola'], kind), 'mixed')
  assert.equal(receiptKind([], kind), 'ready')

  assert.equal(receiptBelongsToTab('ingredients', 'ingredients'), true)
  assert.equal(receiptBelongsToTab('ingredients', 'ready'), false)
  assert.equal(receiptBelongsToTab('mixed', 'ingredients'), true)
  assert.equal(receiptBelongsToTab('mixed', 'ready'), true)
})
