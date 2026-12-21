import assert from 'node:assert/strict'
import test from 'node:test'
import type { Recipe, RecipeLine } from '../lib/api-v2.ts'
import { recipeForSelection } from '../lib/products-panel.ts'

// Suppression 6 of 7, components/admin-products.tsx:57 and :132 (21 Dec 2026). Opening a drink shows what is in it, how
// much of each, and what it costs. The panel shows the recipe that was fetched for the product in front of the admin, and
// never the previous drink's cost while the next one is still on its way.

const line: RecipeLine = { ingredientId: 'ing-1', ingredientName: 'نسكافيه', unit: 'جرام', quantity: 18, unitCost: 0.5, lineCost: 9 }
const recipe = (productId: string, lines: RecipeLine[] = [line]): Recipe => ({
  productId,
  lines,
  totalCost: lines.reduce((sum, l) => sum + l.lineCost, 0),
  recipeStatus: 'Approved',
  recipeApprovedAtUtc: null,
})

test('the drink in front of the admin shows its own recipe and cost', () => {
  const shown = recipeForSelection({ id: 'p1', data: recipe('p1') }, 'p1')
  assert.equal(shown?.productId, 'p1')
  assert.equal(shown?.totalCost, 9)
})

test('a drink with no recipe says so, and is not left loading for ever', () => {
  const shown = recipeForSelection({ id: 'p1', data: recipe('p1', []) }, 'p1')
  assert.deepEqual(shown?.lines, [])
})

test('the previous drink’s recipe is never shown against the next one', () => {
  assert.equal(recipeForSelection({ id: 'p1', data: recipe('p1') }, 'p2'), null)
})

test('nothing selected, or nothing fetched yet, shows no recipe at all', () => {
  assert.equal(recipeForSelection({ id: 'p1', data: recipe('p1') }, null), null)
  assert.equal(recipeForSelection(null, 'p1'), null)
})
