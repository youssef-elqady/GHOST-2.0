import assert from 'node:assert/strict'
import test from 'node:test'
import { baseUnitFor, packCost, packsInStock, stockLabel, unitKindLabel } from '../lib/ingredients.ts'

// Owner's ruling 3 Dec 22:46: milk by the litre carton, tea by the 250 g pack, honey by the 500 g jar, sugar by the kilo.
// The stock is always kept in the base unit; the pack is how a person says it out loud.
const d = (n: number) => String(Math.round(n * 1000) / 1000)

test('each kind has its own base unit and its own word', () => {
  assert.equal(baseUnitFor('Weight'), 'جم')
  assert.equal(baseUnitFor('Volume'), 'مل')
  assert.equal(baseUnitFor('Piece'), 'قطعة')
  assert.equal(unitKindLabel('Weight'), 'وزن')
  assert.equal(unitKindLabel(null), 'غير محددة')
})

test('milk in millilitres reads as cartons of one litre', () => {
  assert.equal(packsInStock(4000, 1000), 4)
  assert.equal(stockLabel(4000, 'مل', 'كرتونة', 1000, d), '4000 مل · 4 كرتونة')
})

test('a part-used carton is shown as it is, not rounded to a whole one', () => {
  assert.equal(packsInStock(4750, 1000), 4.75)
  assert.equal(stockLabel(4750, 'مل', 'كرتونة', 1000, d), '4750 مل · 4.75 كرتونة')
})

test('tea by the pack and honey by the jar keep their own pack names', () => {
  assert.equal(stockLabel(750, 'جم', 'باكو', 250, d), '750 جم · 3 باكو')
  assert.equal(stockLabel(1500, 'جم', 'برطمان', 500, d), '1500 جم · 3 برطمان')
})

test('sugar by the kilo has no pack, so only grams are shown', () => {
  assert.equal(packsInStock(5000, null), null)
  assert.equal(stockLabel(5000, 'جم', null, null, d), '5000 جم')
})

test('an ingredient with no pack name falls back to the plain word', () => {
  assert.equal(stockLabel(2000, 'مل', '  ', 1000, d), '2000 مل · 2 عبوة')
})

test('what one pack costs follows the cost per base unit', () => {
  assert.equal(packCost(0.03, 1000), 30)
  assert.equal(packCost(0.05, 250), 12.5)
  assert.equal(packCost(0.05, null), null)
})

test('a zero or missing pack size never divides by zero', () => {
  assert.equal(packsInStock(100, 0), null)
  assert.equal(packsInStock(100, -5), null)
})
